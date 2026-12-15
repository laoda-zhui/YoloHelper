using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal static class ProjectArchive
{
    private const string Index = "YoloHelper-v1.json";
    private static InvalidDataException Invalid() => new(T("备份不完整或项目数据无效，请检查图片、标注和模型。",
        "Incomplete backup or invalid project. Check images, annotations and models."));

    private static string Transfer(Stream input, Stream output, long expected, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[16384];
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if ((expected -= count) < 0) throw Invalid();
            hash.AppendData(buffer[..count]);
            output.Write(buffer[..count]);
        }
        if (expected != 0) throw Invalid();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static IEnumerable<FileInfo> Walk(DirectoryInfo dir, CancellationToken ct)
    {
        foreach (var entry in dir.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
            if (entry is FileInfo file) yield return file;
            else foreach (var child in Walk((DirectoryInfo)entry, ct)) yield return child;
        }
    }

    private static AnnotationProject Validate(string path, CancellationToken ct)
    {
        using var stream = File.OpenRead(Path.Combine(path, AnnotationProject.MetadataFile));
        var project = JsonSerializer.Deserialize<AnnotationProject>(stream, AnnotationProject.JsonOptions) ?? throw Invalid();
        project.DirectoryPath = path;
        if (string.IsNullOrWhiteSpace(project.Name) || !Enum.IsDefined(project.Task) ||
            project.Categories.Any(c => c == null || string.IsNullOrWhiteSpace(c.Name))) throw Invalid();
        var labels = project.Categories.Select(c => c.Id).ToHashSet();
        if (labels.Count != project.Categories.Count) throw Invalid();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var image in project.Images)
        {
            ct.ThrowIfCancellationRequested();
            if (image == null || !ids.Add(image.Id) || new FileInfo(project.GetImagePath(image)).Length == 0 ||
                image.Annotations.Any(a => a == null || !labels.Contains(a.ClassId))) throw Invalid();
        }
        var runs = Path.Combine(path, "runs");
        if (Directory.Exists(runs))
            foreach (var run in Directory.EnumerateDirectories(runs))
            {
                var record = Path.Combine(run, "history.json");
                if (!File.Exists(record)) continue;
                var info = JsonSerializer.Deserialize<TrainingRun>(File.ReadAllText(record));
                if (info == null || !Enum.IsDefined(info.Task) ||
                    new FileInfo(Path.Combine(run, "trained", "weights", "best.pt")).Length == 0) throw Invalid();
            }
        return project;
    }

    internal static void Save(string source, string destination, IProgress<int> progress, CancellationToken ct)
    {
        UpdateInstaller.EnsurePlainPath(source);
        UpdateInstaller.EnsurePlainPath(destination);
        if (Path.GetFullPath(destination).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)) +
            Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("请将备份保存在项目目录之外。", "Save the backup outside the project folder."));
        if (File.Exists(destination)) throw new IOException(T("备份文件已存在，请选择新文件名。", "This backup already exists. Choose another name."));
        var files = Walk(new(source), ct).ToArray();
        Validate(source, ct);
        string tmp = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var file = files[i];
                    var key = Path.GetRelativePath(source, file.FullName).Replace('\\', '/');
                    using var input = file.OpenRead();
                    using var output = zip.CreateEntry("project/" + key, CompressionLevel.Fastest).Open();
                    hashes.Add(key, Transfer(input, output, file.Length, ct));
                    if (i * 100L / files.Length != (i + 1) * 100L / files.Length)
                        progress.Report((int)((i + 1) * 100L / files.Length));
                }
                using var index = zip.CreateEntry(Index).Open();
                JsonSerializer.Serialize(index, hashes);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, destination, overwrite: false);
        }
        finally { File.Delete(tmp); }
    }

    internal static AnnotationProject Restore(string root, string archive, IProgress<int> progress, CancellationToken ct)
    {
        string projects = Path.Combine(root, "projects");
        UpdateInstaller.EnsurePlainPath(projects);
        Directory.CreateDirectory(projects);
        var staging = Path.Combine(root, ".restore-" + Guid.NewGuid().ToString("N"));
        using var zip = ZipFile.OpenRead(archive);
        var index = zip.GetEntry(Index) ?? throw Invalid();
        if (index.Length is <= 0 or > 128 * 1024 * 1024) throw Invalid();
        using var manifest = index.Open();
        var hashes = JsonSerializer.Deserialize<Dictionary<string,string>>(manifest) ?? throw Invalid();
        var total = hashes.Count;
        if (hashes.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != total) throw Invalid();
        if (total == 0 || total != zip.Entries.Count - 1) throw Invalid();
        if (zip.Entries.Sum(e => e.Length) >= new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace)
            throw new IOException(T("磁盘剩余空间不足，无法恢复项目。", "Insufficient disk space to restore this project."));
        Directory.CreateDirectory(staging);
        try
        {
            int percent = 0;
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry == index) continue;
                if (!entry.FullName.StartsWith("project/", StringComparison.Ordinal)) throw Invalid();
                string key = entry.FullName[8..];
                if (!hashes.Remove(key, out var hash) || key.Split('/').Any(p => p.Length == 0 ||
                    p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw Invalid();
                string file = Path.GetFullPath(Path.Combine(staging, key));
                if (!file.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw Invalid();
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var input = entry.Open();
                using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
                if (Transfer(input, output, entry.Length, ct) != hash) throw Invalid();
                int next = (int)((total - hashes.Count) * 100L / total);
                if (next > percent) progress.Report(percent = next);
            }
            var project = Validate(staging, ct);
            var slug = ProjectDirectoryName.FromDisplayName(project.Name);
            var existing = new ProjectStore(root).LoadProjects().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int n = 1; ; n++)
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.Combine(projects, ProjectDirectoryName.WithSuffix(slug, n));
                string name = n == 1 ? project.Name : $"{project.Name} ({n})";
                if (Path.Exists(target) || existing.Contains(name)) continue;
                if (name != project.Name)
                {
                    var metadata = Path.Combine(staging, AnnotationProject.MetadataFile);
                    var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(metadata))!;
                    document["name"] = name;
                    File.WriteAllText(metadata, document.ToJsonString(AnnotationProject.JsonOptions));
                    project = Validate(staging, ct);
                }
                ct.ThrowIfCancellationRequested();
                Directory.Move(staging, target);
                project.DirectoryPath = target;
                return project;
            }
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}
