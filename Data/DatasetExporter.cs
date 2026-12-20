using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace YoloStudio.Data;

public sealed record DatasetExport(string YamlPath, int TrainCount, int ValidationCount, int PendingCount);

public static class DatasetExporter
{
    internal const double NormalizedCoordinateTolerance = 1e-8;

    private sealed record Sample(ProjectImage Image, string SourcePath, int[] Classes, string[] LabelRows);

    public static DatasetExport Export(AnnotationProject project, string destination, CancellationToken ct = default) =>
        Export(project, destination, ct, compactNames: false);

    internal static DatasetExport ExportForTraining(AnnotationProject project, string destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Python image readers on Windows without long paths fail at MAX_PATH
        // even when .NET successfully copied every sample. Keep manual exports
        // unchanged and shorten only the paired files in deep training folders.
        string train = Path.Combine(Path.GetFullPath(destination), "images", "train");
        if (Path.Combine(train, "0000000000.png").Length >= 260)
            throw new InvalidOperationException(T(
                "训练数据路径过长。请将项目移到较短的工作目录（例如 D:\\YoloHelper）后重试。",
                "The training dataset path is too long. Move the project to a shorter workspace such as D:\\YoloHelper and try again."));
        return Export(project, destination, ct, compactNames: Path.Combine(train, new string('0', 64) + ".png").Length >= 260);
    }

    private static DatasetExport Export(AnnotationProject project, string destination, CancellationToken ct, bool compactNames)
    {
        ct.ThrowIfCancellationRequested();
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException(T("请为数据集选择一个独立目录。", "Choose a separate directory for the dataset."));
        if (File.Exists(destination) || Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException(T("数据集输出目录必须为空，请选择另一个目录。", "The dataset output directory must be empty. Choose another directory."));

        var usedClasses = project.Images.SelectMany(image => image.Annotations).Select(label => label.ClassId).ToHashSet();
        LabelCategory[] categories = project.Categories.Where(category => usedClasses.Contains(category.Id))
            .OrderBy(category => category.Id).ToArray();
        if (categories.Select(category => category.Id).Distinct().Count() != categories.Length ||
            categories.Any(category => string.IsNullOrWhiteSpace(category.Name)))
            throw new InvalidOperationException(T(
                "项目类别有重复编号或空名称，请检查类别设置。",
                "Project classes have duplicate IDs or blank names. Check the class settings."));

        var classIndices = categories.Select((category, index) => (category.Id, index))
            .ToDictionary(category => category.Id, category => category.index);
        var samples = new List<Sample>();
        int pendingCount = 0;
        foreach (ProjectImage image in project.Images.OrderBy(image => image.Id, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (!image.IsNegative && image.Annotations.Count == 0)
            {
                pendingCount++;
                continue;
            }

            string sourcePath = project.GetImagePath(image);
            if (!File.Exists(sourcePath))
                throw new InvalidOperationException(T(
                    $"图片“{image.OriginalName}”的项目副本已丢失，请重新添加。",
                    $"The project copy of “{image.OriginalName}” is missing. Add the image again."));
            if (image.Width <= 0 || image.Height <= 0 || image.IsNegative && image.Annotations.Count > 0)
                throw new InvalidOperationException(T(
                    $"图片“{image.OriginalName}”的尺寸或负样本状态无效。",
                    $"Image “{image.OriginalName}” has invalid dimensions or an invalid negative-sample setting."));

            var labelRows = new List<string>();
            var classes = new HashSet<int>();
            foreach (ImageAnnotation annotation in image.Annotations)
            {
                if (!classIndices.TryGetValue(annotation.ClassId, out int classIndex))
                    throw new InvalidOperationException(T(
                        $"图片“{image.OriginalName}”引用了已删除的类别，请重新选择类别。",
                        $"Image “{image.OriginalName}” refers to a deleted class. Choose another class."));
                labelRows.Add(FormatLabel(project, image, annotation, classIndex));
                classes.Add(classIndex);
            }

            samples.Add(new Sample(image, sourcePath, classes.ToArray(), labelRows.ToArray()));
        }

        HashSet<string> validation = SelectValidation(samples, pendingCount);
        string staging = Path.Combine(parent, ".dataset-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (string split in new[] { "train", "val" })
            {
                Directory.CreateDirectory(Path.Combine(staging, "images", split));
                Directory.CreateDirectory(Path.Combine(staging, "labels", split));
            }

            int index = 0;
            foreach (Sample sample in samples)
            {
                ct.ThrowIfCancellationRequested();
                string split = validation.Contains(sample.Image.Id) ? "val" : "train";
                string id = compactNames ? (++index).ToString("D10", CultureInfo.InvariantCulture) : sample.Image.Id;
                string fileName = compactNames ? id + ".png" : sample.Image.FileName;
                File.Copy(sample.SourcePath, Path.Combine(staging, "images", split, fileName));
                File.WriteAllLines(Path.Combine(staging, "labels", split, id + ".txt"), sample.LabelRows);
            }

            File.WriteAllText(Path.Combine(staging, "data.yaml"), BuildYaml(project, categories));
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
                Directory.Delete(destination);
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }

        return new DatasetExport(Path.Combine(destination, "data.yaml"), samples.Count - validation.Count,
            validation.Count, pendingCount);
    }

    private static HashSet<string> SelectValidation(List<Sample> samples, int pendingCount)
    {
        if (samples.Count(sample => sample.Classes.Length > 0) < 2)
            throw new InvalidOperationException(T(
                $"至少需要两张已标注目标的图片，训练集和验证集各用一张。当前有 {pendingCount} 张待标注图片。",
                $"At least two images with labeled objects are required, one for training and one for validation. {pendingCount} images still need labels."));

        var remaining = samples.SelectMany(sample => sample.Classes).GroupBy(index => index)
            .ToDictionary(group => group.Key, group => group.Count());
        bool CanMove(Sample sample) => sample.Classes.All(index => remaining[index] > 1);
        Sample? firstPositive = samples.FirstOrDefault(sample => sample.Classes.Length > 0 && CanMove(sample));
        if (firstPositive is null)
            throw new InvalidOperationException(T(
                "验证集需要一张带标注的图片，且其中每个类别都要在其它训练图片中出现。请补充含相同类别的标注图片。",
                "The validation set needs an annotated image whose classes all appear in other training images. Annotate more images with the same classes."));

        int desiredCount = TargetValidationCount(samples.Count);
        var validation = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Assign(Sample sample)
        {
            validation.Add(sample.Image.Id);
            foreach (int index in sample.Classes)
                remaining[index]--;
        }

        Assign(firstPositive);
        foreach (Sample sample in samples)
        {
            if (validation.Count == desiredCount)
                break;
            if (!validation.Contains(sample.Image.Id) && CanMove(sample))
                Assign(sample);
        }

        return validation;
    }

    internal static int TargetValidationCount(int sampleCount) =>
        Math.Max(1, (int)Math.Round(sampleCount * 0.2, MidpointRounding.AwayFromZero));

    internal static string FormatLabel(AnnotationProject project, ProjectImage image, ImageAnnotation annotation, int classIndex)
    {
        InvalidOperationException Invalid(string problem) => new(T($"图片“{image.OriginalName}”：{problem}", $"Image “{image.OriginalName}”: {problem}"));
        List<LabelPoint> points = annotation.Points;
        if (points.Any(point => !InImage(point.X, point.Y, image)))
            throw Invalid(T("标注超出图片范围，请调整后再导出。", "An annotation extends beyond the image. Adjust it before exporting."));

        var row = new List<string> { classIndex.ToString(CultureInfo.InvariantCulture) };
        void AddPair(double x, double y)
        {
            row.Add(FormatNumber(x / image.Width));
            row.Add(FormatNumber(y / image.Height));
        }

        if (project.Task is YoloTask.Detect or YoloTask.Pose)
        {
            if (points.Count != 2 || Math.Abs(points[1].X - points[0].X) < 1 || Math.Abs(points[1].Y - points[0].Y) < 1)
                throw Invalid(T("矩形框太小或缺少对角点。", "The box is too small or is missing an opposite corner."));
            AddPair((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2);
            AddPair(Math.Abs(points[1].X - points[0].X), Math.Abs(points[1].Y - points[0].Y));
        }
        else
        {
            double rounding = Math.Max(image.Width, image.Height) * NormalizedCoordinateTolerance / 2;
            if (points.Count < 3 || points.Distinct().Count() != points.Count || !IsSimplePolygon(points, rounding))
                throw Invalid(T("多边形或旋转框须有有效面积，且边不能交叉。", "Polygons and oriented boxes must enclose an area without crossing edges."));
            if (project.Task == YoloTask.Obb && !IsRotatedRectangle(points, rounding))
                throw Invalid(T("旋转框须由四个按顺序排列的矩形角点构成。", "An oriented box must have four rectangle corners in order."));
            foreach (LabelPoint point in points)
                AddPair(point.X, point.Y);
        }

        if (project.Task == YoloTask.Pose)
        {
            if (project.KeypointNames.Count == 0 || annotation.Keypoints.Count != project.KeypointNames.Count ||
                annotation.Keypoints.All(point => point.Visibility == 0))
                throw Invalid(T(
                    "关键点须与当前模板相符，每个实例至少标出一个可见或遮挡点。",
                    "Keypoints must match the current template. Mark at least one visible or occluded point per instance."));
            foreach (PosePoint point in annotation.Keypoints)
            {
                if (point.Visibility is < 0 or > 2 || point.Visibility > 0 && !InImage(point.X, point.Y, image))
                    throw Invalid(T("关键点位置或可见性无效。", "A keypoint has an invalid position or visibility value."));
                AddPair(point.Visibility == 0 ? 0 : point.X, point.Visibility == 0 ? 0 : point.Y);
                row.Add(point.Visibility.ToString(CultureInfo.InvariantCulture));
            }
        }

        return string.Join(' ', row);
    }

    private static bool InImage(double x, double y, ProjectImage image) =>
        x >= -1e-6 && y >= -1e-6 && x <= image.Width + 1e-6 && y <= image.Height + 1e-6;

    private static string FormatNumber(double value) => Math.Clamp(value, 0, 1).ToString("0.########", CultureInfo.InvariantCulture);

    internal static bool IsSimplePolygon(List<LabelPoint> points, double pointRounding)
    {
        double twiceArea = 0;
        double perimeter = 0;
        for (int i = 0; i < points.Count; i++)
        {
            LabelPoint a = points[i];
            LabelPoint b = points[(i + 1) % points.Count];
            twiceArea += a.X * b.Y - a.Y * b.X;
            perimeter += Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
            for (int j = i + 2; j < points.Count && (i != 0 || j < points.Count - 1); j++)
            {
                LabelPoint c = points[j];
                LabelPoint d = points[(j + 1) % points.Count];
                if (EdgesIntersect(a, b, c, d))
                    return false;
            }
        }

        // Normalized coordinate rounding can slightly reduce the area of a one-pixel shape.
        double areaRounding = 2 * pointRounding * (perimeter + points.Count * pointRounding);
        return twiceArea != 0 && Math.Abs(twiceArea) + areaRounding >= 2;
    }

    private static bool EdgesIntersect(LabelPoint a, LabelPoint b, LabelPoint c, LabelPoint d)
    {
        static double Side(LabelPoint start, LabelPoint end, LabelPoint point) =>
            (end.X - start.X) * (point.Y - start.Y) - (end.Y - start.Y) * (point.X - start.X);
        static bool Touches(LabelPoint start, LabelPoint end, LabelPoint point, double side) =>
            Math.Abs(side) < 1e-6 && point.X >= Math.Min(start.X, end.X) && point.X <= Math.Max(start.X, end.X) &&
            point.Y >= Math.Min(start.Y, end.Y) && point.Y <= Math.Max(start.Y, end.Y);

        double abc = Side(a, b, c);
        double abd = Side(a, b, d);
        double cda = Side(c, d, a);
        double cdb = Side(c, d, b);
        return abc * abd < 0 && cda * cdb < 0 || Touches(a, b, c, abc) || Touches(a, b, d, abd) ||
            Touches(c, d, a, cda) || Touches(c, d, b, cdb);
    }

    internal static bool IsRotatedRectangle(List<LabelPoint> points, double pointRounding)
    {
        if (points.Count != 4)
            return false;
        var (a, b, c, d) = (points[0], points[1], points[2], points[3]);
        double abX = b.X - a.X;
        double abY = b.Y - a.Y;
        double bcX = c.X - b.X;
        double bcY = c.Y - b.Y;
        double abLength = Math.Sqrt(abX * abX + abY * abY);
        double bcLength = Math.Sqrt(bcX * bcX + bcY * bcY);
        double scale = abLength * bcLength;
        double edgeRounding = 2 * Math.Sqrt(2) * pointRounding;
        double scaleRounding = edgeRounding * (abLength + bcLength + edgeRounding);
        double cornerTolerance = 0.01 + 4 * pointRounding;
        return scale + scaleRounding >= 1 && Math.Abs(abX * bcX + abY * bcY) <= 0.001 * scale + scaleRounding &&
            Math.Abs(a.X + c.X - b.X - d.X) < cornerTolerance && Math.Abs(a.Y + c.Y - b.Y - d.Y) < cornerTolerance;
    }

    private static string BuildYaml(AnnotationProject project, LabelCategory[] categories)
    {
        var yaml = new StringBuilder();
        yaml.AppendLine("train: images/train");
        yaml.AppendLine("val: images/val");
        yaml.AppendLine($"names: {JsonSerializer.Serialize(categories.Select(category => category.Name))}");
        if (project.Task != YoloTask.Pose)
            return yaml.ToString();

        yaml.AppendLine($"kpt_shape: [{project.KeypointNames.Count}, 3]");
        if (project.KeypointNames.SequenceEqual(ProjectStore.CocoKeypointNames))
            yaml.AppendLine("flip_idx: [0, 2, 1, 4, 3, 6, 5, 8, 7, 10, 9, 12, 11, 14, 13, 16, 15]");
        yaml.AppendLine("kpt_names:");
        string keypointNames = JsonSerializer.Serialize(project.KeypointNames);
        for (int index = 0; index < categories.Length; index++)
            yaml.AppendLine($"  {index}: {keypointNames}");
        return yaml.ToString();
    }
}
