using System.Globalization;
using System.Text.RegularExpressions;

namespace YoloStudio.Services;

internal static class PredictionHistory
{
    internal record Batch(string Directory, WorkspaceStorage.Candidate[] Files)
    {
        internal long Size => Files.Sum(f => f.Size);
    }

    internal static bool IsResult(string[] parts) =>
        parts.Length >= 2 && parts[0] == "predictions" ||
        parts.Length >= 4 && parts[0] == "projects" && parts[2] == "predictions";

    // Older automatic single-image exports used the job ID as the PNG name.
    // Manual exports use prediction.png. Media exports have no reliable provenance.
    private static Batch? Inspect(string path)
    {
        UpdateInstaller.EnsurePlainPath(path);
        var name = Path.GetFileName(path);
        if (!Regex.IsMatch(name, @"^predict-\d{8}-\d{6}-[a-f0-9]{32}$") ||
            !DateTime.TryParseExact(name.Substring(8, 15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var started)) return null;
        string[] names = [name + ".png", "results.csv", "results.json", "results.txt"];
        var entries = new DirectoryInfo(path).EnumerateFileSystemInfos().Take(5).ToArray();
        if (entries.Length != 4 || entries.Any(f => f is not FileInfo file || !names.Contains(file.Name) ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length == 0 ||
            file.LastWriteTimeUtc < started || file.LastWriteTimeUtc > started.AddMinutes(30))) return null;
        var files = entries.Cast<FileInfo>().OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => new WorkspaceStorage.Candidate(f.FullName, f.Length, f.LastWriteTimeUtc)).ToArray();
        if (files.Max(f => f.Modified) - files.Min(f => f.Modified) > TimeSpan.FromSeconds(10)) return null;
        using var csv = File.OpenText(Path.Combine(path, "results.csv"));
        const string expected = "source,frame,class_id,name,confidence,x1,y1,x2,y2";
        Span<char> header = stackalloc char[expected.Length];
        if (csv.ReadBlock(header) != header.Length || !header.SequenceEqual(expected)) return null;
        return new(path, files);
    }

    internal static List<Batch> Find(string root, CancellationToken ct)
    {
        var result = new List<Batch>();
        if (string.IsNullOrWhiteSpace(root)) return result;
        void Visit(string parent)
        {
            var folder = Path.Combine(parent, "predictions");
            if (!Directory.Exists(folder)) return;
            try
            {
                UpdateInstaller.EnsurePlainPath(folder);
                foreach (var path in Directory.EnumerateDirectories(folder, "predict-*"))
                {
                    ct.ThrowIfCancellationRequested();
                    try { if (Inspect(path) is { } batch) result.Add(batch); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        Visit(root);
        var projects = Path.Combine(root, "projects");
        if (Directory.Exists(projects))
        {
            UpdateInstaller.EnsurePlainPath(projects);
            foreach (var project in Directory.EnumerateDirectories(projects))
                if (File.Exists(Path.Combine(project, "project.json"))) Visit(project);
        }
        return result;
    }

    internal static int Remove(string root, IEnumerable<Batch> batches, CancellationToken ct)
    {
        int removed = 0;
        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var parts = Path.GetRelativePath(root, batch.Directory).Split(Path.DirectorySeparatorChar);
                if (parts.Length is not (2 or 4) || !IsResult(parts) || parts[^2] != "predictions" ||
                    Inspect(batch.Directory) is not { } current || !current.Files.SequenceEqual(batch.Files)) continue;
                foreach (var file in current.Files)
                {
                    UpdateInstaller.EnsurePlainPath(file.Path);
                    File.Delete(file.Path);
                }
                Directory.Delete(batch.Directory, recursive: false);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    internal static int Expire(string root, int days)
    {
        if (days is not (7 or 30)) return 0;
        var cutoff = DateTime.UtcNow.AddDays(-days);
        return Remove(root, Find(root, default).Where(b => b.Files.All(f => f.Modified < cutoff)), default);
    }
}
