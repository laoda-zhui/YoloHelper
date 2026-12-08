using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace YoloStudio.Data;

internal sealed record YoloDatasetSample(string ImagePath, string LabelPath);
internal sealed record YoloDatasetSource(IReadOnlyList<string> ClassNames, IReadOnlyList<YoloDatasetSample> Samples);

internal static class YoloDatasetReader
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static YoloDatasetSource Read(string directory, AnnotationProject target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        directory = Path.GetFullPath(directory);
        string yamlPath = Path.Combine(directory, "data.yaml");
        if (!File.Exists(yamlPath))
            throw InvalidLayout();

        string[] classes = ReadMetadata(yamlPath, target, ct);
        var samples = new List<YoloDatasetSample>();
        foreach (string split in new[] { "train", "val" })
        {
            string images = Path.Combine(directory, "images", split);
            string labels = Path.Combine(directory, "labels", split);
            if (!Directory.Exists(images) || !Directory.Exists(labels) ||
                Directory.EnumerateDirectories(images).Any() || Directory.EnumerateDirectories(labels).Any())
                throw InvalidLayout();

            var labelPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.EnumerateFiles(labels))
            {
                ct.ThrowIfCancellationRequested();
                if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                if (!labelPaths.TryAdd(Path.GetFileNameWithoutExtension(path), path))
                    throw new InvalidDataException(T($"标签文件“{Path.GetFileName(path)}”的名称重复。",
                        $"Label file “{Path.GetFileName(path)}” has a duplicate name."));
            }

            foreach (string path in Directory.EnumerateFiles(images).Order(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                if (!Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase)) continue;
                if (!labelPaths.Remove(Path.GetFileNameWithoutExtension(path), out string? labelPath))
                    throw new InvalidDataException(T($"图片“{Path.GetFileName(path)}”缺少同名标签，或有图片重名。",
                        $"Image “{Path.GetFileName(path)}” is missing a matching label or has a duplicate name."));
                samples.Add(new YoloDatasetSample(path, labelPath));
            }

            if (labelPaths.Values.FirstOrDefault() is { } orphan)
                throw new InvalidDataException(T($"标签“{Path.GetFileName(orphan)}”找不到同名的 PNG 图片。",
                    $"Label “{Path.GetFileName(orphan)}” has no matching PNG image."));
        }

        if (samples.Count == 0)
            throw new InvalidDataException(T("数据集中没有可导入的图片。", "The dataset has no images to import."));

        return new YoloDatasetSource(classes, samples);
    }

    private static string[] ReadMetadata(string path, AnnotationProject target, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var keypointNames = new Dictionary<int, string[]>();
        bool readingKeypointNames = false;
        try
        {
            foreach (string raw in File.ReadLines(path, Utf8))
            {
                ct.ThrowIfCancellationRequested();
                string line = raw.Trim();
                if (line.Length == 0) continue;
                int separator = line.IndexOf(':');
                if (separator < 1) throw InvalidLayout();
                string key = line[..separator];
                string value = line[(separator + 1)..].Trim();

                if (char.IsWhiteSpace(raw[0]))
                {
                    if (!readingKeypointNames || !int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                        JsonSerializer.Deserialize<string[]>(value) is not { } names || !keypointNames.TryAdd(index, names))
                        throw InvalidLayout();
                    continue;
                }

                readingKeypointNames = key == "kpt_names";
                if (key is not ("train" or "val" or "names" or "kpt_shape" or "flip_idx" or "kpt_names") ||
                    !fields.TryAdd(key, value) || readingKeypointNames && value.Length != 0)
                    throw InvalidLayout();
            }

            if (fields.GetValueOrDefault("train") != "images/train" || fields.GetValueOrDefault("val") != "images/val" ||
                !fields.TryGetValue("names", out string? classNames))
                throw InvalidLayout();

            if (JsonSerializer.Deserialize<string[]>(classNames) is not { Length: > 0 } classes ||
                classes.Any(name => string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)))
                throw InvalidClassNames();
            classes = classes.Select(name => name.Trim()).ToArray();
            if (classes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != classes.Length)
                throw InvalidClassNames();

            if (target.Task == YoloTask.Pose)
            {
                if (!fields.TryGetValue("kpt_shape", out string? shape) ||
                    JsonSerializer.Deserialize<int[]>(shape) is not [int points, 3] || points < 1 || points != target.KeypointNames.Count ||
                    keypointNames.Count != classes.Length || Enumerable.Range(0, classes.Length).Any(index =>
                        !keypointNames.TryGetValue(index, out string[]? names) || !names.SequenceEqual(target.KeypointNames)))
                    throw new InvalidDataException(T("姿态数据集的关键点名称、顺序或数量与当前项目的模板不一致。",
                        "The pose dataset's keypoint names, order or count do not match the current project template."));
            }
            else if (fields.ContainsKey("kpt_shape") || fields.ContainsKey("kpt_names") || fields.ContainsKey("flip_idx"))
            {
                throw new InvalidDataException(T("此数据集用于姿态关键点任务，请切换到匹配的姿态项目。",
                    "This dataset is for pose estimation. Switch to a matching pose project."));
            }

            return classes;
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            throw InvalidLayout(error);
        }
    }

    public static List<ImageAnnotation> ReadLabels(YoloDatasetSample sample, AnnotationProject target, int width, int height,
        IReadOnlyList<int> classIds, CancellationToken ct = default)
    {
        var annotations = new List<ImageAnnotation>();
        int lineNumber = 0;
        InvalidDataException Invalid(string zh, string en) => new(T(
            $"标签“{Path.GetFileName(sample.LabelPath)}”第 {lineNumber} 行。{zh}",
            $"Label “{Path.GetFileName(sample.LabelPath)}” line {lineNumber}. {en}"));

        try
        {
            foreach (string row in File.ReadLines(sample.LabelPath, Utf8))
            {
                ct.ThrowIfCancellationRequested();
                lineNumber++;
                if (string.IsNullOrWhiteSpace(row)) continue;
                string[] fields = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (!int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out int classIndex) ||
                    (uint)classIndex >= (uint)classIds.Count)
                    throw Invalid("类别编号超出 data.yaml 定义的范围。", "The class index is outside the range defined in data.yaml.");

                bool supportedShape = target.Task switch
                {
                    YoloTask.Detect => fields.Length == 5,
                    YoloTask.Segment => fields.Length >= 7 && fields.Length % 2 == 1,
                    YoloTask.Pose => fields.Length == 5 + 3L * target.KeypointNames.Count,
                    YoloTask.Obb => fields.Length == 9,
                    _ => false
                };
                if (!supportedShape)
                    throw Invalid("标注格式与当前项目的任务不匹配。", "The annotation format does not match the current project task.");

                double Unit(int index)
                {
                    if (!double.TryParse(fields[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                        value is not (>= 0 and <= 1))
                        throw Invalid("坐标必须为 0 到 1 之间的有效数字。", "Coordinates must be valid numbers between 0 and 1.");
                    return value;
                }

                (double Start, double End) BoxAxis(int centerIndex, int lengthIndex, int pixels)
                {
                    const double rounding = DatasetExporter.NormalizedCoordinateTolerance;
                    double center = Unit(centerIndex);
                    double length = Unit(lengthIndex);
                    double start = center - length / 2;
                    if ((length + rounding) * pixels < 1 || start < -rounding || center + length / 2 > 1 + rounding)
                        throw Invalid("矩形框太小或超出图片范围。", "The box is too small or extends beyond the image.");

                    // Export rounds normalized coordinates to eight decimal places.
                    double pixelLength = Math.Max(1, length * pixels);
                    double pixelStart = Math.Clamp(start * pixels, 0, pixels - pixelLength);
                    double pixelEnd = pixelStart + pixelLength;
                    if (pixelEnd - pixelStart < 1)
                        pixelEnd = Math.BitIncrement(pixelEnd);
                    return (pixelStart, pixelEnd);
                }

                var annotation = new ImageAnnotation { ClassId = classIds[classIndex] };
                if (target.Task is YoloTask.Detect or YoloTask.Pose)
                {
                    var (left, right) = BoxAxis(1, 3, width);
                    var (top, bottom) = BoxAxis(2, 4, height);
                    annotation.Points = [new(left, top), new(right, bottom)];
                }
                else
                {
                    for (int index = 1; index < fields.Length; index += 2)
                        annotation.Points.Add(new LabelPoint(Unit(index) * width, Unit(index + 1) * height));

                    List<LabelPoint> points = annotation.Points;
                    double rounding = Math.Max(width, height) * DatasetExporter.NormalizedCoordinateTolerance / 2;
                    if (points.Distinct().Count() != points.Count || !DatasetExporter.IsSimplePolygon(points, rounding))
                        throw Invalid("多边形或旋转框须有有效面积，且边不能交叉。",
                            "Polygons and oriented boxes must enclose an area without crossing edges.");
                    if (target.Task == YoloTask.Obb && !DatasetExporter.IsRotatedRectangle(points, rounding))
                        throw Invalid("旋转框须由四个按顺序排列的矩形角点构成。",
                            "An oriented box must have four rectangle corners in order.");
                }

                if (target.Task == YoloTask.Pose)
                {
                    for (int index = 5; index < fields.Length; index += 3)
                    {
                        double x = Unit(index) * width;
                        double y = Unit(index + 1) * height;
                        if (!int.TryParse(fields[index + 2], NumberStyles.None, CultureInfo.InvariantCulture, out int visibility) ||
                            visibility is < 0 or > 2)
                            throw Invalid("关键点的可见性必须为 0、1 或 2。", "Keypoint visibility must be 0, 1 or 2.");
                        annotation.Keypoints.Add(visibility == 0 ? default : new PosePoint(x, y, visibility));
                    }

                    if (annotation.Keypoints.All(point => point.Visibility == 0))
                        throw Invalid("每个实例至少需要一个可见或遮挡的关键点。",
                            "Every instance needs at least one visible or occluded keypoint.");
                }

                annotations.Add(annotation);
            }
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException(T($"标签“{Path.GetFileName(sample.LabelPath)}”必须使用 UTF-8 编码。",
                $"Label “{Path.GetFileName(sample.LabelPath)}” must use UTF-8 encoding."), error);
        }

        return annotations;
    }

    private static InvalidDataException InvalidLayout(Exception? error = null) => new(T(
        "请选择 YoloHelper 导出的数据集目录。目录应包含 data.yaml、images/train、images/val、labels/train 和 labels/val。",
        "Choose a dataset folder exported by YoloHelper with data.yaml, images/train, images/val, labels/train and labels/val."), error);

    private static InvalidDataException InvalidClassNames() => new(T(
        "data.yaml 中的类别名称必须有效且互不重复。", "Class names in data.yaml must be valid and unique."));
}
