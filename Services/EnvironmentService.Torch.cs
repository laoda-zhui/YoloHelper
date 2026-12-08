using System.Net.Http;

namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    private const string WindowsWheelSuffix = "-cp311-cp311-win_amd64.whl";
    private sealed record WheelPackage(string FileName, string Sha256, string Primary, string Fallback);

    private async Task<bool> InstallTorchAsync(EnvironmentStatus status, Wheel candidate, Action<string> log,
        Action<string, int?> progress, CancellationToken ct)
    {
        string cache = Directory.CreateDirectory(Path.Combine(_downloads, "wheels")).FullName;
        string installed = Path.Combine(status.Prefix, "Lib", "site-packages");
        var packages = new List<string>();
        bool reinstall = false;
        foreach (WheelPackage package in candidate.Packages())
        {
            string destination = Path.Combine(cache, package.FileName);
            string message = T($"正在下载 · {package.FileName}", $"Downloading · {package.FileName}");
            try
            {
                if (await HashMatchesAsync(destination, package.Sha256, ct))
                {
                    log(T($"使用已校验的缓存 · {package.FileName}", $"Using verified cache · {package.FileName}"));
                }
                else
                {
                    progress(message, null);
                    await DownloadWithFallbackAsync(package.Primary, package.Fallback, destination, package.Sha256, log, ct,
                        percent => progress(message, percent == 0 ? null : percent));
                }
                packages.Add(destination);
                string distribution = package.FileName[..^WindowsWheelSuffix.Length] + ".dist-info";
                reinstall |= Directory.Exists(Path.Combine(installed, distribution));
            }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                log(T($"无法获取 {package.FileName} · {error.Message}", $"Could not obtain {package.FileName} · {error.Message}"));
                return false;
            }
        }

        progress(T($"正在安装 PyTorch 和 torchvision · {candidate.DisplayName}",
            $"Installing PyTorch and torchvision · {candidate.DisplayName}"), null);
        return await InstallPipAsync(status, reinstall ? ["--force-reinstall", .. packages] : [.. packages], log, ct) == 0;
    }
}
