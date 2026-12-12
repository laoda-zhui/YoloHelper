using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace YoloStudio.Services;

internal sealed record CameraDevice(string Id, string Name)
{
    public string DisplayName { get; init; } = Name;
}

internal sealed class CameraCaptureException(string message, bool isAccessDenied = false, Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    public bool IsAccessDenied { get; } = isAccessDenied;
}

internal sealed class CameraCapture : ICameraCapture
{
    private const int MaxFrameDimension = 1280;
    private const uint AccessDenied = 0x80070005;
    private const uint SharingViolation = 0x80070020;
    private const uint DeviceBusy = 0x800700AA;
    private const uint DeviceNotConnected = 0x8007048F;
    private const uint CaptureClassNotRegistered = 0x80040154;
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);
    // A timed-out WinRT open can still be unwinding after its caller has returned.
    private static readonly SemaphoreSlim CaptureSlot = new(1, 1);

    // Queue a signal only. Acquire the latest frame when the inference loop can consume it.
    private readonly Channel<bool> frames = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true
    });
    private readonly MediaCapture capture;
    private readonly MediaFrameReader reader;
    private byte[] pixels = [];
    private CameraCaptureException? failure;
    private TimeSpan? previousTimestamp;
    private int disposed;

    private CameraCapture(MediaCapture capture, MediaFrameReader reader)
    {
        this.capture = capture;
        this.reader = reader;
        capture.Failed += CaptureFailed;
        reader.FrameArrived += FrameArrived;
    }

    public static async Task<IReadOnlyList<CameraDevice>> ListAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OpenTimeout);
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)
                .AsTask(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            var ordered = devices.Where(device => device.IsEnabled)
                .OrderByDescending(device => device.IsDefault)
                .ThenBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var groups = ordered.ToLookup(device => device.Name, StringComparer.OrdinalIgnoreCase);
            var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            return ordered.Select(device =>
            {
                if (groups[device.Name].Count() < 2) return new CameraDevice(device.Id, device.Name);
                int index = indices.GetValueOrDefault(device.Name) + 1;
                indices[device.Name] = index;
                return new CameraDevice(device.Id, device.Name) { DisplayName = $"{device.Name} ({index})" };
            }).ToArray();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            throw ToCameraError(unchecked((uint)error.HResult),
                T("无法读取摄像头列表，请刷新后重试。", "Could not list cameras. Refresh and try again."), error);
        }
    }

    // MediaCapture requires its first initialization on the UI STA.
    public static async Task<CameraCapture> OpenAsync(CameraDevice device, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OpenTimeout);
        var pending = OpenCoreAsync(device, timeout.Token);
        try
        {
            return await pending.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            _ = ReleaseLateCaptureAsync(pending);
            ct.ThrowIfCancellationRequested();
            throw new CameraCaptureException(T(
                "打开摄像头超时，请检查设备连接或是否被其他应用占用。",
                "Opening the camera timed out. Check its connection or whether another app is using it."));
        }
        catch (CameraCaptureException) { throw; }
        catch (Exception error)
        {
            throw ToCameraError(unchecked((uint)error.HResult),
                T("无法打开选定的摄像头，请检查连接或关闭占用摄像头的应用。",
                    "Could not open the selected camera. Check its connection or close any app using it."), error);
        }
    }

    private static async Task<CameraCapture> OpenCoreAsync(CameraDevice device, CancellationToken ct)
    {
        await CaptureSlot.WaitAsync(ct);
        MediaCapture? capture = null;
        MediaFrameReader? reader = null;
        CameraCapture? session = null;
        try
        {
            bool MatchesDevice(MediaFrameSourceInfo info) => info.SourceKind == MediaFrameSourceKind.Color &&
                string.Equals(info.DeviceInformation?.Id, device.Id, StringComparison.OrdinalIgnoreCase);

            var groups = await MediaFrameSourceGroup.FindAllAsync().AsTask(ct);
            var group = groups.FirstOrDefault(candidate => candidate.SourceInfos.Any(MatchesDevice));
            var settings = new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly
            };
            if (group is not null) settings.SourceGroup = group;
            else settings.VideoDeviceId = device.Id;
            capture = new MediaCapture();
            await capture.InitializeAsync(settings).AsTask(ct).ConfigureAwait(false);
            var source = capture.FrameSources.Values
                .Where(source => source.Info.SourceKind == MediaFrameSourceKind.Color &&
                    (group is null || MatchesDevice(source.Info)))
                .OrderByDescending(source => source.Info.MediaStreamType == MediaStreamType.VideoPreview)
                .ThenByDescending(source => source.Info.MediaStreamType == MediaStreamType.VideoRecord)
                .FirstOrDefault() ?? throw new CameraCaptureException(T(
                    "该摄像头没有可用的彩色视频流。", "This camera has no usable color video stream."));
            reader = await CreateReaderAsync(capture, source, ct).ConfigureAwait(false);
            session = new CameraCapture(capture, reader);
            var status = await reader.StartAsync().AsTask(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (status != MediaFrameReaderStartStatus.Success)
            {
                throw status switch
                {
                    MediaFrameReaderStartStatus.DeviceNotAvailable => ToCameraError(DeviceNotConnected, ""),
                    var busy when OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063) &&
                        busy == MediaFrameReaderStartStatus.ExclusiveControlNotAvailable => ToCameraError(DeviceBusy, ""),
                    MediaFrameReaderStartStatus.OutputFormatNotSupported => new CameraCaptureException(T(
                        "该摄像头的视频格式无法读取。", "The camera's video format could not be read.")),
                    _ => new CameraCaptureException(T("无法启动摄像头采集。", "Could not start camera capture."))
                };
            }
            return session;
        }
        catch
        {
            if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
            else await ReleaseAsync(capture, reader).ConfigureAwait(false);
            throw;
        }
    }

    private static Task<MediaFrameReader> CreateReaderAsync(MediaCapture capture, MediaFrameSource source, CancellationToken ct)
    {
        var format = source.CurrentFormat.VideoFormat;
        uint largest = Math.Max(format.Width, format.Height);
        if (largest <= MaxFrameDimension)
            return capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8).AsTask(ct);
        double scale = (double)MaxFrameDimension / largest;
        var size = new BitmapSize
        {
            Width = EvenSize(format.Width),
            Height = EvenSize(format.Height)
        };
        return capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8, size).AsTask(ct);

        uint EvenSize(uint value) => Math.Max(2, (uint)Math.Round(value * scale / 2) * 2);
    }

    public async Task<BitmapSource> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FrameTimeout);
        try
        {
            while (await frames.Reader.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
            {
                frames.Reader.TryRead(out _);
                if (Volatile.Read(ref failure) is { } error) throw error;
                using var frame = reader.TryAcquireLatestFrame();
                if (frame is null || (previousTimestamp.HasValue && frame.SystemRelativeTime == previousTimestamp))
                    continue;
                using var bitmap = frame.VideoMediaFrame?.SoftwareBitmap;
                if (bitmap is null) continue;
                var image = CopyImage(bitmap, ref pixels);
                previousTimestamp = frame.SystemRelativeTime;
                ct.ThrowIfCancellationRequested();
                return image;
            }
            throw Volatile.Read(ref failure) ?? new CameraCaptureException(T(
                "摄像头已停止采集。", "The camera has stopped capturing."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw Volatile.Read(ref failure) ?? new CameraCaptureException(T(
                "摄像头没有返回画面，请检查设备连接后重试。", "The camera stopped sending frames. Check its connection and try again."));
        }
        catch (CameraCaptureException) { throw; }
        catch (Exception error)
        {
            throw ToCameraError(unchecked((uint)error.HResult),
                T("无法读取摄像头画面，请检查连接后重试。", "Could not read the camera image. Check its connection and try again."), error);
        }
    }

    private static BitmapSource CopyImage(SoftwareBitmap bitmap, ref byte[] pixels)
    {
        using var converted = bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8
            ? null
            : SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        var source = converted ?? bitmap;
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        int stride = checked(width * 4);
        int size = checked(stride * height);
        if (pixels.Length != size) pixels = new byte[size];
        source.CopyToBuffer(pixels.AsBuffer());
        // WPF copies into its own WIC bitmap. Reuse the staging buffer and ignore unused camera alpha.
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        image.Freeze();
        return image;
    }

    private void FrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args) => frames.Writer.TryWrite(true);

    private void CaptureFailed(MediaCapture sender, MediaCaptureFailedEventArgs args)
    {
        Volatile.Write(ref failure, ToCameraError(args.Code,
            T("摄像头已断开或停止采集，请检查设备后重试。",
                "The camera disconnected or stopped capturing. Check the device and try again.")));
        frames.Writer.TryComplete();
    }

    private static CameraCaptureException ToCameraError(uint code, string fallback, Exception? inner = null) => code switch
    {
        AccessDenied => new CameraCaptureException(T(
            "Windows 拒绝了摄像头权限，请在系统设置中允许桌面应用访问摄像头。",
            "Windows denied camera access. Allow desktop apps to access the camera in Windows Settings."),
            isAccessDenied: true, innerException: inner),
        SharingViolation or DeviceBusy => new CameraCaptureException(T(
            "摄像头正被其他应用占用，关闭该应用后重试。",
            "Another app is using the camera. Close it and try again."), innerException: inner),
        DeviceNotConnected => new CameraCaptureException(T(
            "摄像头当前不可用，请重新连接并刷新设备列表。",
            "The camera is unavailable. Reconnect it and refresh the camera list."), innerException: inner),
        CaptureClassNotRegistered => new CameraCaptureException(T(
            "Windows 缺少摄像头所需的媒体组件。Windows N 版可在可选功能中安装 Media Feature Pack。",
            "Windows media components required for camera capture are missing. On Windows N, install the Media Feature Pack from Optional features."), innerException: inner),
        _ => new CameraCaptureException(fallback, innerException: inner)
    };

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        frames.Writer.TryComplete();
        try
        {
            reader.FrameArrived -= FrameArrived;
            capture.Failed -= CaptureFailed;
        }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Could not detach camera events: {0}", error.Message); }
        finally { await ReleaseAsync(capture, reader).ConfigureAwait(false); }
    }

    private static async Task ReleaseAsync(MediaCapture? capture, MediaFrameReader? reader)
    {
        try
        {
            if (reader is not null)
            {
                using var timeout = new CancellationTokenSource(StopTimeout);
                await reader.StopAsync().AsTask(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Could not stop camera reader: {0}", error.Message); }
        finally
        {
            try { reader?.Dispose(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Could not dispose camera reader: {0}", error.Message); }
            try { capture?.Dispose(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Could not dispose camera: {0}", error.Message); }
            finally { CaptureSlot.Release(); }
        }
    }

    private static async Task ReleaseLateCaptureAsync(Task<CameraCapture> pending)
    {
        try
        {
            await using var lateCapture = await pending.ConfigureAwait(false);
        }
        catch (Exception error) { System.Diagnostics.Trace.TraceInformation("Camera open canceled: {0}", error.Message); }
    }
}
