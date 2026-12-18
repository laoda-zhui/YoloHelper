using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace YoloStudio.Data;

public enum YoloTask { Detect, Segment, Pose, Obb }

public readonly record struct LabelPoint(double X, double Y);
public readonly record struct PosePoint(double X, double Y, int Visibility);

public sealed class LabelCategory
{
    public int Id { get; init; }
    public string Name { get; set; } = "";
}

public sealed class ImageAnnotation
{
    public int ClassId { get; set; }
    public List<LabelPoint> Points { get; set; } = [];
    public List<PosePoint> Keypoints { get; set; } = [];
}

public sealed class ProjectImage
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsNegative { get; set; }
    public List<ImageAnnotation> Annotations { get; set; } = [];
}

public sealed record ImportResult(IReadOnlyList<ProjectImage> Added, int SkippedCount, IReadOnlyList<string> Errors);

public sealed record ModelDetails(string Name, string Notes, bool Favorite);

public sealed class AnnotationProject
{
    internal const string MetadataFile = "project.json";

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string Name { get; init; } = "";
    public Guid ProjectId { get; set; }
    public YoloTask Task { get; init; }
    public IReadOnlyList<string> KeypointNames { get; init; } = [];
    public List<LabelCategory> Categories { get; init; } = [];
    public Dictionary<string, ModelDetails> ModelInfo { get; set; } = [];
    public List<string> ModelOrder { get; set; } = [];
    public string? BestModel { get; set; }
    public HashSet<string> IgnoredFindings { get; init; } = [];
    public List<ProjectImage> Images { get; init; } = [];

    [JsonInclude]
    public int NextCategoryId { get; private set; }

    [JsonIgnore]
    public string DirectoryPath { get; internal set; } = "";

    [JsonIgnore]
    public string FolderName => Path.GetFileName(Path.TrimEndingDirectorySeparator(DirectoryPath));

    public override string ToString() => Name;

    public string GetImagePath(ProjectImage image)
    {
        if (image.Id.Length != 64 || image.Id.Any(character => !Uri.IsHexDigit(character)) ||
            !string.Equals(image.FileName, image.Id + ".png", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(T("项目包含无效的图片文件名。", "The project contains an invalid image filename."));
        }

        return Path.Combine(DirectoryPath, "images", image.FileName);
    }

    public LabelCategory AddCategory(string name)
    {
        var category = new LabelCategory
        {
            Id = Math.Max(NextCategoryId, Categories.Select(item => item.Id).DefaultIfEmpty(-1).Max() + 1),
            Name = ValidateCategoryName(name)
        };
        NextCategoryId = category.Id + 1;
        Categories.Add(category);
        return category;
    }

    public string ValidateCategoryName(string name, int? categoryId = null)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            throw new InvalidOperationException(T("请输入有效的类别名称。", "Enter a valid class name."));
        if (Categories.Any(category => category.Id != categoryId &&
                string.Equals(name, category.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(T($"类别“{name}”已存在。", $"Class “{name}” already exists."));
        return name;
    }

    public void Save()
    {
        if (string.IsNullOrEmpty(DirectoryPath))
            throw new InvalidOperationException(T("项目的保存目录未设置。", "The project save directory is missing."));

        string destination = Path.Combine(DirectoryPath, MetadataFile);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(DirectoryPath);
        try
        {
            using (FileStream stream = File.Create(temporary))
                JsonSerializer.Serialize(stream, this, JsonOptions);
            if (File.Exists(destination))
            {
                var backup = Path.Combine(DirectoryPath, "backups");
                Directory.CreateDirectory(backup);
                var file = Path.Combine(backup, $"labels-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json");
                File.Copy(destination, file);
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                File.Move(temporary, destination, overwrite: true);
                try
                {
                    foreach (var old in Directory.GetFiles(backup, "labels-*.json")
                        .Where(path => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"^labels-[0-9]{8}-[0-9]{6}-[0-9]{7}\.json$"))
                        .OrderDescending().Skip(10)) File.Delete(old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            else File.Move(temporary, destination);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal AnnotationProject SnapshotForDatasetImport() => new()
    {
        ProjectId = ProjectId, Name = Name, Task = Task, KeypointNames = KeypointNames, NextCategoryId = NextCategoryId,
        ModelOrder = [.. ModelOrder], ModelInfo = new(ModelInfo), BestModel = BestModel, IgnoredFindings = [.. IgnoredFindings], DirectoryPath = DirectoryPath, Categories = [.. Categories], Images = [.. Images]
    };

    internal IReadOnlyList<ProjectImage> ApplyDatasetImport(AnnotationProject snapshot)
    {
        var updated = new List<ProjectImage>();
        for (int index = 0; index < Images.Count; index++)
        {
            if (ReferenceEquals(Images[index], snapshot.Images[index])) continue;
            Images[index].Annotations = snapshot.Images[index].Annotations;
            Images[index].IsNegative = snapshot.Images[index].IsNegative;
            updated.Add(Images[index]);
        }
        Images.AddRange(snapshot.Images.Skip(Images.Count));
        Categories.AddRange(snapshot.Categories.Skip(Categories.Count));
        NextCategoryId = snapshot.NextCategoryId;
        return updated;
    }

    public ImportResult ImportFiles(IEnumerable<string> paths, Func<string, ProjectImage?>? findRemoved = null, Action<string>? onCreated = null)
    {
        var added = new List<ProjectImage>();
        var errors = new List<string>();
        var existing = Images.Select(image => image.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int skipped = 0;
        foreach (string path in paths)
        {
            try
            {
                using FileStream source = File.OpenRead(path);
                string id = Convert.ToHexStringLower(SHA256.HashData(source));
                if (existing.Contains(id))
                {
                    skipped++;
                    continue;
                }

                if (findRemoved?.Invoke(id) is { } restored && File.Exists(GetImagePath(restored)))
                {
                    Images.Add(restored);
                    added.Add(restored);
                    existing.Add(id);
                    continue;
                }

                source.Position = 0;
                BitmapSource bitmap = ProjectImageFile.Decode(source);
                var image = new ProjectImage
                {
                    Id = id,
                    FileName = id + ".png",
                    OriginalName = Path.GetFileName(path),
                    Width = bitmap.PixelWidth,
                    Height = bitmap.PixelHeight
                };
                string target = GetImagePath(image);
                bool existed = File.Exists(target);
                ProjectImageFile.WritePng(bitmap, target);
                if (!existed) onCreated?.Invoke(target);
                Images.Add(image);
                added.Add(image);
                existing.Add(id);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                NotSupportedException or FormatException or ArgumentException or InvalidOperationException)
            {
                errors.Add(T($"{Path.GetFileName(path)}：{error.Message}", $"{Path.GetFileName(path)}: {error.Message}"));
            }
        }

        if (added.Count > 0)
        {
            try
            {
                Save();
            }
            catch
            {
                Images.RemoveRange(Images.Count - added.Count, added.Count);
                throw;
            }
        }

        return new ImportResult(added, skipped, errors);
    }
}
