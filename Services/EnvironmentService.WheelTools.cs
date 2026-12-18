using System.Diagnostics;
using System.Net.Http;

namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    private async Task<bool> HasOfflinePairAsync(Wheel wheel, CancellationToken ct)
    {
        foreach (var package in wheel.Packages())
            if (!await HashMatchesAsync(Path.Combine(_downloads, "wheels", package.FileName), package.Sha256, ct))
                return false;
        return true;
    }

    private static async Task<string[]> RankSourcesAsync(string[] sources, Action<string> log, CancellationToken ct)
    {
        if (sources.Length < 2) return sources;
        log(T("正在测试下载源响应速度…", "Checking mirror response times…"));
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        var results = await Task.WhenAll(sources.Select(async url =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                using var response = await Downloader.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token);
                if (response.IsSuccessStatusCode) return (url, time: watch.ElapsedMilliseconds);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { }
            return (url, time: long.MaxValue);
        }));
        ct.ThrowIfCancellationRequested();
        return results.OrderBy(r => r.time).Select(r => r.url).ToArray();
    }

    internal sealed class WheelFailure(string message, WheelPackage[] packages) : IOException(message)
    {
        internal WheelPackage[] Packages { get; } = packages;
    }

    private static readonly Wheel[] ExportChoices = [CpuWheel, Cuda128, Cuda126, Cuda118];
    internal static string[] WheelOptions => ExportChoices.Select(w => $"{w.DisplayName} · PyTorch {w.Torch}").ToArray();

    internal async Task<string> TransferWheelsAsync(string folder, int? choice, Action<string> log,
        Action<string, int> progress, CancellationToken ct)
    {
        UpdateInstaller.EnsurePlainPath(Path.Combine(_root, "deployment.lock"));
        Directory.CreateDirectory(_root);
        using var held = File.Open(Path.Combine(_root, "deployment.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        bool import = choice == null;
        var wheel = import ? SupportedWheels.FirstOrDefault(w =>
            w.Packages().All(p => File.Exists(Path.Combine(folder, p.FileName))))
            : ExportChoices[choice!.Value];
        if (wheel == null) throw new InvalidDataException(T("请选择同时含匹配的 torch 和 torchvision 安装包的文件夹。",
            "Choose a folder containing matching torch and torchvision wheels."));
        var output = import ? Path.Combine(_downloads, "wheels") : Path.Combine(folder, $"YoloHelper-{wheel.Tag}-{wheel.Torch}");
        UpdateInstaller.EnsurePlainPath(output);
        Directory.CreateDirectory(output);
        var files = new List<(string source, string destination, WheelPackage package)>();
        foreach (var package in wheel.Packages())
        {
            ct.ThrowIfCancellationRequested();
            string dest = Path.Combine(output, package.FileName);
            UpdateInstaller.EnsurePlainPath(dest);
            if (await HashMatchesAsync(dest, package.Sha256, ct)) continue;
            if (File.Exists(dest)) throw new IOException(T($"请先移走校验失败的文件：{dest}", $"Move the invalid file before retrying: {dest}"));
            var source = import ? Path.Combine(folder, package.FileName) : AutomaticInstallerPath(package.FileName);
            UpdateInstaller.EnsurePlainPath(source);
            if (!await HashMatchesAsync(source, package.Sha256, ct))
            {
                if (import) throw new InvalidDataException(T($"校验失败：{package.FileName}", $"Checksum failed: {package.FileName}"));
                await DownloadWithFallbackAsync(package.Sources, source, package.Sha256, log, ct, n => progress(package.FileName, n));
            }
            files.Add((source, dest, package));
        }
        foreach (var (source, destination, package) in files)
        {
            var tmp = destination + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var input = File.OpenRead(source))
                await using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await input.CopyToAsync(stream, ct);
                if (!await HashMatchesAsync(tmp, package.Sha256, ct)) throw new InvalidDataException(package.FileName);
                ct.ThrowIfCancellationRequested();
                File.Move(tmp, destination);
            }
            finally { File.Delete(tmp); }
        }
        return output;
    }
}
