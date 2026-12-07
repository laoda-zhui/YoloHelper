using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace YoloStudio.Data;

public sealed record DatasetExport(string YamlPath, int TrainCount, int ValidationCount, int PendingCount);

public static class DatasetExporter
{
    private sealed record Sample(ProjectImage Image, string SourcePath, int[] Classes, string[] LabelRows);

    public static DatasetExport Export(AnnotationProject project, string destination, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("请为数据集选择一个独立目录。");
        if (File.Exists(destination) || Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException("数据集输出目录必须为空，请选择另一个目录。");

        var usedClasses = project.Images.SelectMany(image => image.Annotations).Select(label => label.ClassId).ToHashSet();
        LabelCategory[] categories = project.Categories.Where(category => usedClasses.Contains(category.Id))
            .OrderBy(category => category.Id).ToArray();
        if (categories.Select(category => category.Id).Distinct().Count() != categories.Length ||
            categories.Any(category => string.IsNullOrWhiteSpace(category.Name)))
            throw new InvalidOperationException("项目类别有重复编号或空名称，请检查类别设置。");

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
                throw new InvalidOperationException($"图片“{image.OriginalName}”的项目副本已丢失，请重新添加。");
            if (image.Width <= 0 || image.Height <= 0 || image.IsNegative && image.Annotations.Count > 0)
                throw new InvalidOperationException($"图片“{image.OriginalName}”的尺寸或负样本状态无效。");

            var labelRows = new List<string>();
            var classes = new HashSet<int>();
            foreach (ImageAnnotation annotation in image.Annotations)
            {
                if (!classIndices.TryGetValue(annotation.ClassId, out int classIndex))
                    throw new InvalidOperationException($"图片“{image.OriginalName}”引用了已删除的类别，请重新选择类别。");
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

            foreach (Sample sample in samples)
            {
                ct.ThrowIfCancellationRequested();
                string split = validation.Contains(sample.Image.Id) ? "val" : "train";
                File.Copy(sample.SourcePath, Path.Combine(staging, "images", split, sample.Image.FileName));
                File.WriteAllLines(Path.Combine(staging, "labels", split, sample.Image.Id + ".txt"), sample.LabelRows);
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
            throw new InvalidOperationException($"至少需要两张已标注目标的图片，训练集和验证集各用一张。当前有 {pendingCount} 张待标注图片。");

        var remaining = samples.SelectMany(sample => sample.Classes).GroupBy(index => index)
            .ToDictionary(group => group.Key, group => group.Count());
        bool CanMove(Sample sample) => sample.Classes.All(index => remaining[index] > 1);
        Sample? firstPositive = samples.FirstOrDefault(sample => sample.Classes.Length > 0 && CanMove(sample));
        if (firstPositive is null)
            throw new InvalidOperationException("验证集需要一张带标注的图片，且其中每个类别都要在其它训练图片中出现。请补充含相同类别的标注图片。");

        int desiredCount = Math.Max(1, (int)Math.Round(samples.Count * 0.2, MidpointRounding.AwayFromZero));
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

    private static string FormatLabel(AnnotationProject project, ProjectImage image, ImageAnnotation annotation, int classIndex)
    {
        InvalidOperationException Invalid(string problem) => new($"图片“{image.OriginalName}”：{problem}");
        List<LabelPoint> points = annotation.Points;
        if (points.Any(point => !InImage(point.X, point.Y, image)))
            throw Invalid("标注超出图片范围，请调整后再导出。");

        var row = new List<string> { classIndex.ToString(CultureInfo.InvariantCulture) };
        void AddPair(double x, double y)
        {
            row.Add(FormatNumber(x / image.Width));
            row.Add(FormatNumber(y / image.Height));
        }

        if (project.Task is YoloTask.Detect or YoloTask.Pose)
        {
            if (points.Count != 2 || Math.Abs(points[1].X - points[0].X) < 1 || Math.Abs(points[1].Y - points[0].Y) < 1)
                throw Invalid("矩形框太小或缺少对角点。");
            AddPair((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2);
            AddPair(Math.Abs(points[1].X - points[0].X), Math.Abs(points[1].Y - points[0].Y));
        }
        else
        {
            if (points.Count < 3 || points.Distinct().Count() != points.Count || !IsSimplePolygon(points))
                throw Invalid("多边形或旋转框须有有效面积，且边不能交叉。");
            if (project.Task == YoloTask.Obb && !IsRotatedRectangle(points))
                throw Invalid("旋转框须由四个按顺序排列的矩形角点构成。");
            foreach (LabelPoint point in points)
                AddPair(point.X, point.Y);
        }

        if (project.Task == YoloTask.Pose)
        {
            if (project.KeypointNames.Count == 0 || annotation.Keypoints.Count != project.KeypointNames.Count ||
                annotation.Keypoints.All(point => point.Visibility == 0))
                throw Invalid("关键点须与当前模板相符，每个实例至少标出一个可见或遮挡点。");
            foreach (PosePoint point in annotation.Keypoints)
            {
                if (point.Visibility is < 0 or > 2 || point.Visibility > 0 && !InImage(point.X, point.Y, image))
                    throw Invalid("关键点位置或可见性无效。");
                AddPair(point.Visibility == 0 ? 0 : point.X, point.Visibility == 0 ? 0 : point.Y);
                row.Add(point.Visibility.ToString(CultureInfo.InvariantCulture));
            }
        }

        return string.Join(' ', row);
    }

    private static bool InImage(double x, double y, ProjectImage image) =>
        x >= -1e-6 && y >= -1e-6 && x <= image.Width + 1e-6 && y <= image.Height + 1e-6;

    private static string FormatNumber(double value) => Math.Clamp(value, 0, 1).ToString("0.########", CultureInfo.InvariantCulture);

    private static bool IsSimplePolygon(List<LabelPoint> points)
    {
        double twiceArea = 0;
        for (int i = 0; i < points.Count; i++)
        {
            LabelPoint a = points[i];
            LabelPoint b = points[(i + 1) % points.Count];
            twiceArea += a.X * b.Y - a.Y * b.X;
            for (int j = i + 2; j < points.Count && (i != 0 || j < points.Count - 1); j++)
            {
                LabelPoint c = points[j];
                LabelPoint d = points[(j + 1) % points.Count];
                if (EdgesIntersect(a, b, c, d))
                    return false;
            }
        }

        return Math.Abs(twiceArea) >= 2;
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

    private static bool IsRotatedRectangle(List<LabelPoint> points)
    {
        if (points.Count != 4)
            return false;
        var (a, b, c, d) = (points[0], points[1], points[2], points[3]);
        double abX = b.X - a.X;
        double abY = b.Y - a.Y;
        double bcX = c.X - b.X;
        double bcY = c.Y - b.Y;
        double scale = Math.Sqrt((abX * abX + abY * abY) * (bcX * bcX + bcY * bcY));
        return scale >= 1 && Math.Abs(abX * bcX + abY * bcY) <= 0.001 * scale &&
            Math.Abs(a.X + c.X - b.X - d.X) < 0.01 && Math.Abs(a.Y + c.Y - b.Y - d.Y) < 0.01;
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
