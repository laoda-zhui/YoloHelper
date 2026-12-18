namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    internal IEnumerable<string> CleanupTargets(bool environments, string? existingPython)
    {
        if (environments)
        {
            foreach (var prefix in WorkspacePrefixes(_root).Append(_managedConda))
            {
                string marker = OwnerMarker(prefix);
                if (!File.Exists(marker)) continue;
                UpdateInstaller.EnsurePlainPath(marker);
                UpdateInstaller.EnsurePlainPath(prefix);
                if (new FileInfo(marker).Length != 0) continue;
                if (Directory.Exists(prefix))
                {
                    if (!File.Exists(Path.Combine(prefix, "conda-meta", "history")) ||
                        !File.Exists(Path.Combine(prefix, "python.exe")) ||
                        existingPython?.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase) == true) continue;
                    var nested = Path.Combine(prefix, "envs");
                    if (Directory.Exists(nested) && Directory.EnumerateFileSystemEntries(nested).Any()) continue;
                    yield return prefix;
                }
                yield return marker;
            }
            yield break;
        }

        foreach (var name in SupportedWheels.SelectMany(w => w.Packages()).Select(p => p.FileName)
                     .Append(InstallerName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = Path.Combine(_automaticInstallers, name);
            if (File.Exists(path)) yield return path;
            if (File.Exists(path + ".partial")) yield return path + ".partial";
        }
        foreach (var name in new[] { "pip", "conda" })
        {
            var path = Path.Combine(_downloads, name);
            if (Directory.Exists(path) && File.Exists(OwnerMarker(path)))
            {
                UpdateInstaller.EnsurePlainPath(OwnerMarker(path));
                if (new FileInfo(OwnerMarker(path)).Length != 0) continue;
                yield return path;
                yield return OwnerMarker(path);
            }
        }
    }

    private string CacheDirectory(string name)
    {
        var path = Path.Combine(_downloads, name);
        UpdateInstaller.EnsurePlainPath(path);
        if (!Directory.Exists(path)) ClaimDirectory(path);
        return path;
    }
}
