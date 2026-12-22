using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal sealed record ModelClassInfo(string[] Names, string? Dataset);
internal sealed record LiveHit(string? Name, double Score, double X, double Y);
internal sealed record LiveFrame(BitmapSource Image, LiveHit[] Hits, long CapturedAt, double Milliseconds = 0)
{
    public LiveHit? FindTriggerHit(string? triggerClass) => Hits
        .Where(hit => triggerClass is null || string.Equals(hit.Name, triggerClass, StringComparison.Ordinal))
        .MaxBy(hit => hit.Score);
}

internal static partial class YoloRunner
{
    private static readonly JsonSerializerOptions LiveJson = new(JsonSerializerDefaults.Web);

    public static async Task<ModelClassInfo> ReadModelClassesAsync(EnvironmentStatus environment, string model, CancellationToken ct)
    {
        var job = Directory.CreateDirectory(Path.Combine(environment.Root, "temp", "classes-" + NewId())).FullName;
        try
        {
            var weights = Path.Combine(job, "model" + Path.GetExtension(model));
            var packages = await new EnvironmentService(environment.Root).InferencePackagesAsync(environment, model, ct);
            await CopyAsync(model, weights, ct).ConfigureAwait(false);
            var result = await RunAsync(environment, ["classes", "--model", weights], _ => { }, null, null, ct, packagesDirectory: packages, predictionDirectory: job)
                .ConfigureAwait(false);
            string? dataset = result.TryGetProperty("dataset", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            if (string.IsNullOrWhiteSpace(dataset) || dataset.Length > 255 || dataset.Any(char.IsControl)) dataset = null;
            return new ModelClassInfo(ReadClasses(result), dataset);
        }
        finally
        {
            try { Directory.Delete(job, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string[] ReadClasses(JsonElement payload) =>
        payload.GetProperty("names").Deserialize<string[]>(LiveJson)?
            .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl))
            .Distinct(StringComparer.Ordinal).ToArray() ?? [];

    public static Task RunLiveAsync(EnvironmentStatus environment, string device, string model, LiveWindow window, Rect? region,
        double confidence, string? triggerClass, Action<string> status, Func<LiveFrame, Task> onFrame, CancellationToken ct, DrawingOptions drawing) =>
        RunLiveWorkerAsync(environment, device, model, confidence, triggerClass, status, async (source, predict, token) =>
        {
            bool? wasCapturing = null;
            while (window.IsAvailable)
            {
                token.ThrowIfCancellationRequested();
                long capturedAt = Environment.TickCount64;
                bool captured;
                LiveCaptureArea area;
                using (var stream = File.Create(source))
                    captured = window.TryCaptureJpeg(stream, region, out area);
                if (captured != wasCapturing)
                {
                    wasCapturing = captured;
                    if (!captured)
                        status(T("已暂停。请还原窗口或移开遮挡，识别区域露出后会自动继续。", "Paused. Restore or uncover the target to resume automatically."));
                }
                if (captured)
                {
                    var frame = await predict(capturedAt).ConfigureAwait(false);
                    if (region is not null || area.IsPartial)
                        frame = frame with { Hits = frame.Hits.Select(area.ToClient)
                            .Where(hit => double.IsFinite(hit.X) && double.IsFinite(hit.Y)).ToArray() };
                    token.ThrowIfCancellationRequested();
                    await onFrame(frame).ConfigureAwait(false);
                }
                await Task.Delay(captured ? 65 : 200, token).ConfigureAwait(false);
            }
            status(T("目标窗口已关闭。", "The target window closed."));
        }, ct, drawing);

    public static Task RunCameraAsync(EnvironmentStatus environment, string device, string model, double confidence,
        Func<CancellationToken, Task<(BitmapSource Image, long Generation)>> getFrame, Action<string> status,
        Func<LiveFrame, long, Task> onFrame, CancellationToken ct, DrawingOptions drawing, int maxFrameDimension) =>
        RunLiveWorkerAsync(environment, device, model, confidence, null, status, async (source, predict, token) =>
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var (image, generation) = await getFrame(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                long capturedAt = Environment.TickCount64;
                // Keep the JPEG exchange bounded even for high-resolution cameras.
                int dimension = Math.Max(image.PixelWidth, image.PixelHeight);
                if (dimension > maxFrameDimension)
                {
                    double scale = maxFrameDimension / (double)dimension;
                    image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
                }
                var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var stream = File.Create(source)) encoder.Save(stream);
                var frame = await predict(capturedAt).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await onFrame(frame, generation).ConfigureAwait(false);
            }
        }, ct, drawing);

    private static async Task RunLiveWorkerAsync(EnvironmentStatus environment, string device, string model,
        double confidence, string? triggerClass, Action<string> status,
        Func<string, Func<long, Task<LiveFrame>>, CancellationToken, Task> runSource, CancellationToken ct, DrawingOptions drawing)
    {
        var job = Directory.CreateDirectory(Path.Combine(environment.Root, "temp", "live-" + NewId())).FullName;
        try
        {
            var weights = Path.Combine(job, "model" + Path.GetExtension(model));
            var packages = await new EnvironmentService(environment.Root).InferencePackagesAsync(environment, model, ct);
            var source = Path.Combine(job, "frame.jpg");
            var output = Path.Combine(job, "preview.jpg");
            await CopyAsync(model, weights, ct).ConfigureAwait(false);
            var info = EnvironmentService.CreatePythonStartInfo(environment, ["-u",
                Path.Combine(AppContext.BaseDirectory, "Worker", "runner.py"), "live", "--model", weights, "--device", device,
                "--image", source, "--output", output, "--confidence", confidence.ToString(CultureInfo.InvariantCulture), .. drawing.Arguments]);
            if (packages != null) info.Environment["PYTHONPATH"] = packages;
            info.RedirectStandardInput = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            info.StandardErrorEncoding = Encoding.UTF8;
            info.Environment["YOLO_CONFIG_DIR"] = Path.Combine(job, "ultralytics-settings");
            info.Environment["YOLO_OFFLINE"] = "true";
            ct.ThrowIfCancellationRequested();
            using var worker = Process.Start(info) ?? throw new InvalidOperationException(T("无法启动实时识别。", "Could not start live prediction."));
            using var cancellation = ct.Register(StopWorker);
            using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = session.Token;
            var errors = new Queue<string>();
            var readErrors = Task.Run(async () =>
            {
                while (await worker.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    errors.Enqueue(TerminalCommands.Replace(line, ""));
                    if (errors.Count > 5) errors.Dequeue();
                }
            });

            void StopWorker()
            {
                try { if (!worker.HasExited) worker.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }

            async Task<JsonElement> ReadEventAsync(string kind)
            {
                while (await worker.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                {
                    if (!line.StartsWith(EventPrefix, StringComparison.Ordinal)) continue;
                    using var payload = JsonDocument.Parse(line.AsMemory(EventPrefix.Length));
                    if (payload.RootElement.GetProperty("kind").GetString() == kind)
                        return payload.RootElement.Clone();
                }
                throw await WorkerExitAsync().ConfigureAwait(false);
            }

            async Task<Exception> WorkerExitAsync()
            {
                await readErrors.ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (errors.Count > 0) return new InvalidOperationException(string.Join(Environment.NewLine, errors));
                return new InvalidOperationException(worker.HasExited ? WorkerExitMessage(worker.ExitCode) :
                    T("实时识别进程已断开。", "The live prediction worker disconnected."));
            }

            async Task<LiveFrame> PredictAsync(long capturedAt)
            {
                token.ThrowIfCancellationRequested();
                await worker.StandardInput.WriteLineAsync("frame".AsMemory(), token).ConfigureAwait(false);
                await worker.StandardInput.FlushAsync(token).ConfigureAwait(false);
                var data = await ReadEventAsync("frame").ConfigureAwait(false);
                var hits = data.GetProperty("hits").Deserialize<LiveHit[]>(LiveJson)
                    ?? throw new InvalidDataException(T("实时识别结果无效。", "Invalid live prediction results."));
                using var image = File.OpenRead(output);
                return new LiveFrame(ProjectImageFile.Decode(image), hits, capturedAt, data.GetProperty("ms").GetDouble());
            }

            async Task RunSessionAsync()
            {
                status(T("正在加载模型…", "Loading the model…"));
                var ready = await ReadEventAsync("ready").ConfigureAwait(false);
                if (triggerClass is not null && !ReadClasses(ready).Contains(triggerClass, StringComparer.Ordinal))
                    throw new InvalidOperationException(T("所选类别已不在当前模型里。请重新选择类别。", "The selected class is no longer in this model. Choose a class again."));
                await runSource(source, PredictAsync, token).ConfigureAwait(false);
            }

            var exited = worker.WaitForExitAsync();
            try
            {
                var running = RunSessionAsync();
                // Stop a source awaiting frames if its worker exits independently.
                if (await Task.WhenAny(running, exited).ConfigureAwait(false) == exited)
                    session.Cancel();
                await running.ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException && (ct.IsCancellationRequested || exited.IsCompletedSuccessfully))
            {
                throw await WorkerExitAsync().ConfigureAwait(false);
            }
            finally
            {
                StopWorker();
                await exited.ConfigureAwait(false);
                await readErrors.ConfigureAwait(false);
            }
        }
        finally
        {
            try { Directory.Delete(job, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
