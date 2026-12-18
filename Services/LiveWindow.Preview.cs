using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Versioning;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace YoloStudio.Services;

internal sealed partial class LiveWindow
{
    // Capture one client image for the region picker only. Never use this frame for input.
    internal async Task<(BitmapSource Image, LiveCaptureArea Area)?> TryWindowPreviewAsync(CancellationToken token)
    {
        if (!IsShown) return null;
        try
        {
            return await Task.Run(async () => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)
                ? await ReadWindowAsync(token) : null, token);
        }
        catch (Exception error) when (error is ExternalException or UnauthorizedAccessException or
            NotSupportedException or InvalidOperationException or ArgumentException or InvalidCastException or
            TimeoutException or OperationCanceledException or TypeLoadException or DllNotFoundException or EntryPointNotFoundException)
        {
            // An unavailable capture API or a window closing mid-frame can still allow a desktop preview.
            return null;
        }
    }

    [SupportedOSPlatform("windows10.0.18362")]
    private async Task<(BitmapSource, LiveCaptureArea)?> ReadWindowAsync(CancellationToken token)
    {
        if (!GraphicsCaptureSession.IsSupported() || !IsShown || !TryGetClient(out var client) ||
            DwmGetWindowAttribute(handle, ExtendedFrameBounds, out NativeRect bounds, Marshal.SizeOf<NativeRect>()) != 0)
            return null;

        var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var pointer = factory.CreateForWindow(handle, ref iid);
        GraphicsCaptureItem item;
        try { item = GraphicsCaptureItem.FromAbi(pointer); }
        finally { Marshal.Release(pointer); }

        var size = item.Size;
        int x = client.Left - bounds.Left, y = client.Top - bounds.Top;
        if (size.Width != bounds.Right - bounds.Left || size.Height != bounds.Bottom - bounds.Top ||
            x < 0 || y < 0 || client.Right > bounds.Right || client.Bottom > bounds.Bottom ||
            size.Width * (long)size.Height > 24_000_000) return null;

        using var device = CreateCaptureDevice();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) session.IsCursorCaptureEnabled = false;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.FrameArrived += (_, _) => ready.TrySetResult();
        token.ThrowIfCancellationRequested();
        session.StartCapture();
        await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(1400), token);
        using var frame = pool.TryGetNextFrame();
        if (frame is null || frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
            return null;

        using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(token);
        if (!IsShown || !TryGetClient(out var current) || current != client ||
            bitmap.PixelWidth != size.Width || bitmap.PixelHeight != size.Height) return null;

        int stride = size.Width * 4;
        var pixels = new byte[stride * size.Height];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        var source = BitmapSource.Create(size.Width, size.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        var image = new CroppedBitmap(source, new System.Windows.Int32Rect(x, y, client.Width, client.Height));
        image.Freeze();
        return (image, new LiveCaptureArea(client, client));
    }

    private static IDirect3DDevice CreateCaptureDevice()
    {
        const uint bgraSupport = 0x20, sdkVersion = 7;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, bgraSupport, 0, 0, sdkVersion, out var device, 0, 0));
        try
        {
            var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in iid, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var result));
                try { return MarshalInterface<IDirect3DDevice>.FromAbi(result); }
                finally { Marshal.Release(result); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally { Marshal.Release(device); }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint window, ref Guid iid);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int type, nint software, uint flags,
        nint levels, uint count, uint version, out nint device, nint level, nint context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
}
