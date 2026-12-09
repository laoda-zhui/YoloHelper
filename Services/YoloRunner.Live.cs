using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal sealed record ModelClassInfo(string[] Names, string? Dataset);
internal sealed record LiveHit(string? Name, double Score, double X, double Y);
internal sealed record LiveFrame(BitmapSource Image, LiveHit[] Hits, long CapturedAt)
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
            var weights = Path.Combine(job, "model.pt");
            await CopyAsync(model, weights, ct).ConfigureAwait(false);
            var result = await RunAsync(environment, ["classes", "--model", weights], _ => { }, null, null, ct, predictionDirectory: job)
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

    public static async Task RunLiveAsync(EnvironmentStatus environment, string device, string model, LiveWindow window, Rect? region,
        double confidence, string? triggerClass, Action<string> status, Func<LiveFrame, Task> onFrame, CancellationToken ct)
    {
        var job = Directory.CreateDirectory(Path.Combine(environment.Root, "temp", "live-" + NewId())).FullName;
        try
        {
            var weights = Path.Combine(job, "model.pt");
            var source = Path.Combine(job, "frame.jpg");
            var output = Path.Combine(job, "preview.jpg");
            await CopyAsync(model, weights, ct).ConfigureAwait(false);
            var info = EnvironmentService.CreatePythonStartInfo(environment, ["-u",
                Path.Combine(AppContext.BaseDirectory, "Worker", "runner.py"), "live", "--model", weights, "--device", device,
                "--image", source, "--output", output, "--confidence", confidence.ToString(CultureInfo.InvariantCulture)]);
            info.RedirectStandardInput = true;
            info.Environment["YOLO_CONFIG_DIR"] = Path.Combine(job, "ultralytics-settings");
            ct.ThrowIfCancellationRequested();
            using var worker = Process.Start(info) ?? throw new InvalidOperationException(T("无法启动实时识别。", "Could not start live prediction."));
            using var cancellation = ct.Register(StopWorker);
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
                while (await worker.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (!line.StartsWith(EventPrefix, StringComparison.Ordinal)) continue;
                    using var payload = JsonDocument.Parse(line.AsMemory(EventPrefix.Length));
                    if (payload.RootElement.GetProperty("kind").GetString() == kind)
                        return payload.RootElement.Clone();
                }
                await readErrors.ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException(errors.Count == 0
                    ? T("实时识别进程已退出。", "The live prediction worker exited.")
                    : string.Join(Environment.NewLine, errors));
            }

            try
            {
                status(T("正在加载模型…", "Loading the model…"));
                var ready = await ReadEventAsync("ready").ConfigureAwait(false);
                if (triggerClass is not null && !ReadClasses(ready).Contains(triggerClass, StringComparer.Ordinal))
                    throw new InvalidOperationException(T("所选类别已不在当前模型里。请重新选择类别。", "The selected class is no longer in this model. Choose a class again."));
                bool? wasCapturing = null;
                while (window.IsAvailable)
                {
                    ct.ThrowIfCancellationRequested();
                    if (worker.HasExited) await ReadEventAsync("frame").ConfigureAwait(false);
                    bool captured = false;
                    LiveCaptureArea area = default;
                    long capturedAt = Environment.TickCount64;
                    if (window.IsForeground)
                    {
                        using var stream = File.Create(source);
                        captured = window.TryCaptureJpeg(stream, region, out area);
                    }
                    if (captured != wasCapturing)
                    {
                        wasCapturing = captured;
                        if (!captured)
                            status(T("已暂停。请将选定窗口切到前台，保持内容可见。", "Paused. Bring the selected window to the front and keep it visible."));
                    }
                    if (captured)
                    {
                        await worker.StandardInput.WriteLineAsync("frame".AsMemory(), ct).ConfigureAwait(false);
                        await worker.StandardInput.FlushAsync(ct).ConfigureAwait(false);
                        var data = await ReadEventAsync("frame").ConfigureAwait(false);
                        var hits = data.GetProperty("hits").Deserialize<LiveHit[]>(LiveJson)
                            ?? throw new InvalidDataException(T("实时识别结果无效。", "Invalid live prediction results."));
                        if (region is not null)
                            hits = hits.Select(area.ToClient).Where(hit => double.IsFinite(hit.X) && double.IsFinite(hit.Y)).ToArray();
                        using var image = File.OpenRead(output);
                        var frame = new LiveFrame(ProjectImageFile.Decode(image), hits, capturedAt);
                        ct.ThrowIfCancellationRequested();
                        await onFrame(frame).ConfigureAwait(false);
                    }
                    await Task.Delay(captured ? 65 : 200, ct).ConfigureAwait(false);
                }
                status(T("目标窗口已关闭。", "The target window closed."));
            }
            finally
            {
                StopWorker();
                await worker.WaitForExitAsync().ConfigureAwait(false);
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
