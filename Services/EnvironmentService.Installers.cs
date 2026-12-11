namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    private string AutomaticInstallerPath(string fileName)
    {
        string path = Path.Combine(_automaticInstallers, fileName);
        UpdateInstaller.EnsurePlainPath(path);
        Directory.CreateDirectory(_automaticInstallers);
        return path;
    }

    internal void CleanInstallersAfterTraining(EnvironmentStatus environment, Action<string> log)
    {
        if (!environment.IsManaged || !string.Equals(environment.Prefix, _prefix, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(OwnerMarker(_prefix)) || !Directory.Exists(_automaticInstallers)) return;

        int removed = 0;
        try
        {
            UpdateInstaller.EnsurePlainPath(_automaticInstallers);
            using var heldLock = File.Open(Path.Combine(_root, "deployment.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var names = SupportedWheels.SelectMany(wheel => wheel.Packages()).Select(package => package.FileName)
                .Append(InstallerName).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                string path = Path.Combine(_automaticInstallers, name);
                if (!File.Exists(path)) continue;
                try
                {
                    UpdateInstaller.EnsurePlainPath(path);
                    File.Delete(path);
                    removed++;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    log(T($"安装包暂未清理 · {name} · {error.Message}", $"Could not clean up installer · {name} · {error.Message}"));
                }
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log(T($"暂未清理自动下载安装包 · {error.Message}", $"Automatic installers were not cleaned up · {error.Message}"));
        }
        if (removed != 0)
            log(T($"已清理 {removed} 个自动下载安装包。", $"Cleaned up {removed} automatically downloaded installers."));
    }
}
