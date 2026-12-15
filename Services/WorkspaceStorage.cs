using System.Text.RegularExpressions;

namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    internal static readonly Lazy<HashSet<string>> InstallerNames = new(() => SupportedWheels
        .SelectMany(w => w.Packages()).Select(p => p.FileName).Append(InstallerName)
        .ToHashSet(StringComparer.OrdinalIgnoreCase));
}

internal static class WorkspaceStorage
{
    internal record Candidate(string Path, long Size, DateTime Modified);
    internal record Usage(long[] Bytes, List<Candidate> Files, int Skipped);
    internal static string Size(long value)
    {
        double n = value;
        int i = 0;
        while (n >= 1024 && i < 4) { n /= 1024; i++; }
        return $"{n:0.##} {new[] { "B", "KB", "MB", "GB", "TB" }[i]}";
    }

    private static readonly Regex Job = new(@"^(image|live|predict|annotate|media|labels|frames|classes|onnx)-\d{8}-\d{6}-[a-f0-9]{32}$");
    private static bool Eligible(string root, FileInfo file)
    {
        var parts = Path.GetRelativePath(root, file.FullName).Split(Path.DirectorySeparatorChar);
        if (parts.Length == 3 && parts[0] == "downloads" && parts[1] == "automatic-installers")
            return EnvironmentService.InstallerNames.Value.Contains(parts[2]);
        return parts.Length >= 3 && parts[0] == "temp" && Job.IsMatch(parts[1]) &&
               file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7);
    }

    internal static Usage Scan(string root, CancellationToken ct)
    {
        var usage = new Usage(new long[6], [], 0);
        int skipped = 0;
        if (!Directory.Exists(root)) return usage;
        UpdateInstaller.EnsurePlainPath(root);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(root));
        while (pending.TryPop(out var dir))
        {
            try
            {
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped++; continue; }
                    if (entry is DirectoryInfo sub) { pending.Push(sub); continue; }
                    var file = (FileInfo)entry;
                    var parts = Path.GetRelativePath(root, file.FullName).Split(Path.DirectorySeparatorChar);
                    string top = parts[0].ToLowerInvariant();
                    int group = PredictionHistory.IsResult(parts) ? 5 : top switch
                    {
                        "envs" or "miniconda3" or "onnx-runtime" or "auto-label" => 0,
                        "downloads" or "temp" => 1,
                        _ when file.Extension.ToLowerInvariant() is ".pt" or ".onnx" or ".safetensors" => 3,
                        "projects" or "runs" => 2,
                        _ => 4
                    };
                    usage.Bytes[group] += file.Length;
                    if (group == 1 && Eligible(root, file))
                        usage.Files.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        return usage with { Skipped = skipped };
    }

    internal static int Clean(string root, List<Candidate> files, CancellationToken ct)
    {
        var path = Path.Combine(root, "deployment.lock");
        UpdateInstaller.EnsurePlainPath(path);
        using var held = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        int removed = 0;
        foreach (var item in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                UpdateInstaller.EnsurePlainPath(item.Path);
                var file = new FileInfo(item.Path);
                if (!file.Exists || file.LastWriteTimeUtc != item.Modified || file.Length != item.Size || !Eligible(root, file)) continue;
                file.Delete();
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return removed;
    }
}
