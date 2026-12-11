using System.Net.Http;

namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    private const string WindowsWheelSuffix = "-cp311-cp311-win_amd64.whl";
    private sealed record WheelPackage(string FileName, string Sha256, string[] Sources);

    private async Task<bool> InstallTorchAsync(EnvironmentStatus status, Wheel candidate, Action<string> log,
        Action<string, int?> progress, CancellationToken ct)
    {
        string offline = Path.Combine(_downloads, "wheels");
        string installed = Path.Combine(status.Prefix, "Lib", "site-packages");
        var packages = new List<string>();
        bool reinstall = false;
        foreach (WheelPackage package in candidate.Packages())
        {
            string destination = Path.Combine(offline, package.FileName);
            string message = T($"正在下载 · {package.FileName}", $"Downloading · {package.FileName}");
            try
            {
                if (!await HashMatchesAsync(destination, package.Sha256, ct))
                {
                    if (File.Exists(destination))
                        log(T($"离线安装包校验失败，改用自动下载目录 · {destination}",
                            $"The offline package failed verification. Using the automatic download folder · {destination}"));
                    destination = AutomaticInstallerPath(package.FileName);
                    if (!await HashMatchesAsync(destination, package.Sha256, ct))
                        await DownloadWheelAsync(package, destination, log, percent => progress(message, percent), ct);
                }
                log(T($"使用已校验的安装包 · {package.FileName}", $"Using verified package · {package.FileName}"));
                packages.Add(destination);
                string distribution = package.FileName[..^WindowsWheelSuffix.Length] + ".dist-info";
                reinstall |= Directory.Exists(Path.Combine(installed, distribution));
            }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                string details = WheelDownloadDetails(error);
                log(T($"无法获取 {package.FileName} · {details}", $"Could not obtain {package.FileName} · {details}"));
                return false;
            }
        }

        progress(T($"正在安装 PyTorch 和 torchvision · {candidate.DisplayName}",
            $"Installing PyTorch and torchvision · {candidate.DisplayName}"), null);
        return await InstallPipAsync(status, reinstall ? ["--force-reinstall", .. packages] : [.. packages], log, ct) == 0;
    }

    private static async Task DownloadWheelAsync(WheelPackage package, string destination, Action<string> log,
        Action<int?> progress, CancellationToken ct)
    {
        for (int i = 0; i < package.Sources.Length; i++)
        {
            string source = package.Sources[i];
            progress(null);
            try
            {
                await DownloadAsync(source, destination, package.Sha256, log, ct, percent => progress(percent));
                return;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && i + 1 < package.Sources.Length &&
                error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                string host = new Uri(source).Host;
                string details = WheelDownloadDetails(error);
                log(T($"下载失败，正在尝试备用地址 · {host} · {details}",
                    $"Download failed. Trying the next source · {host} · {details}"));
            }
        }
    }

    private static string WheelDownloadDetails(Exception error)
    {
        string cause = error.GetBaseException().Message;
        return error.Message == cause ? cause : $"{error.Message} · {cause}";
    }
}
