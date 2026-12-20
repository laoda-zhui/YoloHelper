using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace YoloStudio.Services;

internal sealed class PreparedGestureModel(EnvironmentStatus environment, string? packages)
    : PythonSession(environment, packages, ["gesture-session"])
{
    internal static string Marker(EnvironmentStatus env) => Path.Combine(env.Root, "auto-label", "gesture.ready");

    internal async Task SendAsync(List<string>? arguments, Action<string> log, Action<int?>? progress, CancellationToken ct)
    {
        await ExchangeAsync(arguments, log, progress, ct).ConfigureAwait(false);
        if (arguments != null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Marker(Environment))!);
            File.WriteAllText(Marker(Environment), "1");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log(ex.Message); }
    }
}

internal class PythonSession : IDisposable
{
    internal sealed class NativeCrashException(string message) : InvalidOperationException(message);

    private readonly Process worker;
    private string? lastError;
    private bool disposed;
    internal EnvironmentStatus Environment { get; }
    internal bool Alive => !disposed && !worker.HasExited;
    internal PythonSession(EnvironmentStatus environment, string? packages, string[] command, string? job = null)
    {
        Environment = environment;
        var start = EnvironmentService.CreatePythonStartInfo(environment,
            ["-u", Path.Combine(AppContext.BaseDirectory, "Worker", "runner.py"), .. command]);
        if (job != null) start.Environment["YOLO_CONFIG_DIR"] = Path.Combine(job, "ultralytics-settings");
        if (packages != null) start.Environment["PYTHONPATH"] = packages;
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
        worker = Process.Start(start) ?? throw new InvalidOperationException(T("模型进程启动失败", "Cannot start model worker"));
        worker.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lastError = e.Data; };
        worker.BeginErrorReadLine();
    }

    internal async Task<JsonElement> ExchangeAsync(List<string>? arguments, Action<string> log, Action<int?>? progress, CancellationToken ct)
    {
        using var registration = ct.Register(Stop);
        try
        {
            if (arguments != null)
                await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(arguments)).ConfigureAwait(false);
            const string prefix = "YOLO_STUDIO_EVENT ";
            while (await worker.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                using var json = JsonDocument.Parse(line.AsMemory(prefix.Length));
                var message = json.RootElement;
                switch (message.GetProperty("kind").GetString())
                {
                    case "state": log(message.GetProperty("message").GetString()!); break;
                    case "progress": progress?.Invoke(message.GetProperty("percent").Deserialize<int?>()); break;
                    case "error": throw new InvalidOperationException(message.GetProperty("message").GetString());
                    case "complete": return message.Clone();
                }
            }
            // stdout may close before the final stderr event or exit code arrives.
            // Bound the wait in case a child inherited one of the pipe handles.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try { await worker.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            if (worker.HasExited && worker.ExitCode == unchecked((int)0xC0000005))
                throw new NativeCrashException(T(
                    "模型进程异常退出（0xC0000005）。请在部署页重新检测环境，或更换 Python 环境。",
                    "Model worker crashed (0xC0000005). Check the environment on the Setup page or choose another Python environment."));
            if (lastError is not null) throw new InvalidOperationException(lastError);
            if (worker.HasExited)
                throw new InvalidOperationException(T($"模型进程已退出，错误代码 {worker.ExitCode}。请重新检测环境。",
                    $"Model worker exited with code {worker.ExitCode}. Check the environment again."));
            throw new InvalidOperationException(T("模型进程已断开，请重试。", "Model worker disconnected. Try again."));
        }
        finally { ct.ThrowIfCancellationRequested(); }
    }

    private void Stop()
    {
        try { if (Alive) worker.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        Stop();
        disposed = true;
        worker.Dispose();
    }
}
