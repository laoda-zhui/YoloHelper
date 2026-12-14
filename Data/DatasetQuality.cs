using System.Numerics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YoloStudio.Data;

internal sealed record QualityIssue(ProjectImage? Image, string Reason, bool Blocking = false, ProjectImage? Related = null, string? Rule = null)
{
    // Capture the state at scan time, even when the user edits labels before clicking Ignore.
    internal string? Key { get; } = Blocking || Image == null || Rule == null ? null : BuildKey(Rule, Image, Related);

    private static string BuildKey(string rule, ProjectImage image, ProjectImage? related)
    {
        string Signature(ProjectImage item)
        {
            if (rule is not ("missing-label" or "tiny" or "overlap")) return item.Id;
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(item.Annotations);
            return item.Id + ":" + Convert.ToHexString(SHA256.HashData(bytes));
        }
        var first = Signature(image);
        if (related == null) return rule + ":" + first;
        var second = Signature(related);
        if (string.CompareOrdinal(first, second) > 0) (first, second) = (second, first);
        return $"{rule}:{first}:{second}";
    }

    internal bool IsIgnored(AnnotationProject project) => !Blocking && Key != null && project.IgnoredFindings.Contains(Key);

    internal bool TrySetIgnored(AnnotationProject project, bool ignore, Window owner)
    {
        if (Blocking || Key == null) return false;
        if (IsIgnored(project) == ignore) return true;
        if (ignore) project.IgnoredFindings.Add(Key);
        else project.IgnoredFindings.Remove(Key);
        try { project.Save(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ignore) project.IgnoredFindings.Remove(Key);
            else project.IgnoredFindings.Add(Key);
            MessageDialog.ShowNotice(owner, T("无法保存忽略设置", "Could not save review preferences"), ex.Message, true);
            return false;
        }
    }

    public string Name => Image is null ? T("整个项目", "Project") : FileName(Image);
    public string Level => Blocking ? T("需修复", "Required") : T("建议复核", "Review");
    public string Detail => Related is null ? Reason : $"{Reason} · {FileName(Related)}";
    public string Title => $"{Level} · {Reason} · {Name}" + (Related == null ? "" : $" ↔ {FileName(Related)}");
    internal static string FileName(ProjectImage image) => string.IsNullOrEmpty(image.OriginalName) ? image.FileName : image.OriginalName;
}

internal sealed record CategoryCount(string Name, int Images, int Labels, string Suggestion);
internal sealed record QualityReport(int Positive, int Negative, int Pending, List<QualityIssue> Issues, CategoryCount[] Counts)
{
    internal List<QualityIssue> Ignored { get; } = [];
    internal bool Blocked => Issues.Any(i => i.Blocking);
    internal bool NeedsReview => Issues.Count != 0 || Counts.Any(c => c.Suggestion.Length > 0);
}

internal static class DatasetQuality
{
    private sealed record Fingerprint(ProjectImage Image, ulong Hash, byte[] Colors);

    internal static QualityReport Scan(AnnotationProject project, IProgress<int> progress, CancellationToken ct)
    {
        var issues = new List<QualityIssue>();
        var totals = project.Categories.ToDictionary(c => c.Id, _ => (Images: 0, Labels: 0));
        var exact = new Dictionary<string, ProjectImage>();
        var bands = new Dictionary<(int, ushort), List<Fingerprint>>();
        var positives = new List<int[]>();
        int pending = 0, negative = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < project.Images.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var image = project.Images[i];
            bool labeled = image.Annotations.Count > 0;
            bool used = labeled || image.IsNegative;
            if (!used) pending++;
            else if (!labeled) negative++;
            else
            {
                if (image.IsNegative) issues.Add(new(image, T("负样本仍有标注", "Negative image has annotations"), true));
                var groups = image.Annotations.GroupBy(a => a.ClassId).ToArray();
                positives.Add(groups.Select(g => g.Key).ToArray());
                foreach (var group in groups)
                {
                    if (totals.TryGetValue(group.Key, out var count))
                        totals[group.Key] = (count.Images + 1, count.Labels + group.Count());
                    else issues.Add(new(image, T("标注引用了不存在的类别", "Unknown label class"), true));
                }
                if (image.Width > 0 && image.Height > 0) InspectLabels(project, image, issues, ct);
            }
            try
            {
                using var file = File.OpenRead(project.GetImagePath(image));
                string digest = Convert.ToHexString(SHA256.HashData(file));
                file.Position = 0;
                var bitmap = ProjectImageFile.Decode(file);
                if (bitmap.PixelWidth != image.Width || bitmap.PixelHeight != image.Height)
                    issues.Add(new(image, T("图片尺寸与项目记录不一致", "Dimensions differ from project metadata"), used, Rule: "dimensions"));
                if (Math.Min(image.Width, image.Height) < 160)
                    issues.Add(new(image, T($"分辨率偏低 · {image.Width} × {image.Height}", $"Low resolution · {image.Width} × {image.Height}"), Rule: "resolution"));
                var fp = Analyze(image, bitmap, issues);
                bool duplicate = !exact.TryAdd(digest, image);
                var reference = duplicate ? exact[digest] : FindSimilar(fp, bands);
                if (reference != null)
                {
                    issues.Add(new(image, duplicate ? T("重复图片", "Duplicate image") : T("相似图片", "Similar image"), false, reference, duplicate ? "duplicate" : "similar"));
                    var more = image.Annotations.Count >= reference.Annotations.Count ? image : reference;
                    var fewer = more == image ? reference : image;
                    if (!fewer.IsNegative && more.Annotations.Count > fewer.Annotations.Count)
                        issues.Add(new(fewer, T("疑似漏标，标注数少于相似图", "Possible missing labels compared with similar image"), false, more, "missing-label"));
                    if (duplicate && labeled && !reference.IsNegative && reference.Annotations.Count == 0) exact[digest] = image;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
                ArgumentException or NotSupportedException or FormatException or System.Runtime.InteropServices.COMException)
            {
                issues.Add(new(image, T("图片缺失、损坏或无法读取", "Image missing, damaged or unreadable"), used, Rule: "unreadable"));
            }
            if (clock.ElapsedMilliseconds >= 100 || i + 1 == project.Images.Count)
            {
                progress.Report(i + 1);
                clock.Restart();
            }
        }
        ct.ThrowIfCancellationRequested();
        if (positives.Count < 2)
            issues.Add(new(null, T("至少需要两张标有目标的图片，供训练和验证使用。", "Label objects in at least two images for training and validation."), true));
        else if (!positives.Any(ids => ids.All(id => totals.GetValueOrDefault(id).Images > 1)))
            issues.Add(new(null, T("无法划分验证集，请补充含相同类别的标注图片。", "Validation split unavailable. Label more images containing the same classes."), true));
        int max = totals.Values.Select(c => c.Images).DefaultIfEmpty().Max();
        var counts = project.Categories.Select(c =>
        {
            var n = totals[c.Id];
            var tip = n.Images == 0 ? T("无样本", "No samples") : n.Images * 5L <= max ? T("样本偏少", "Underrepresented") :
                n.Images == 1 ? T("仅一张", "Only one") : "";
            return new CategoryCount(c.Name, n.Images, n.Labels, tip);
        }).OrderByDescending(c => c.Images).ToArray();
        var report = new QualityReport(positives.Count, negative, pending, [], counts);
        foreach (var issue in issues.OrderByDescending(x => x.Blocking))
            (issue.IsIgnored(project) ? report.Ignored : report.Issues).Add(issue);
        return report;
    }

    private static void InspectLabels(AnnotationProject project, ProjectImage image, List<QualityIssue> issues, CancellationToken ct)
    {
        var boxes = new List<(int Id, Rect Box)>();
        bool overlap = false, tiny = false;
        foreach (var annotation in image.Annotations)
        {
            ct.ThrowIfCancellationRequested();
            try { DatasetExporter.FormatLabel(project, image, annotation, 0); }
            catch (InvalidOperationException e) { issues.Add(new(image, e.Message, true)); continue; }
            var p = annotation.Points;
            var box = new Rect(new Point(p.Min(a => a.X), p.Min(a => a.Y)), new Point(p.Max(a => a.X), p.Max(a => a.Y)));
            tiny |= box.Width < 4 || box.Height < 4;
            if (!overlap)
            {
                foreach (var previous in boxes)
                {
                    if (annotation.ClassId != previous.Id) continue;
                    var intersect = Rect.Intersect(box, previous.Box);
                    if (intersect.IsEmpty) continue;
                    double area = intersect.Width * intersect.Height;
                    if (area >= .9 * (box.Width * box.Height + previous.Box.Width * previous.Box.Height - area))
                    {
                        overlap = true;
                        break;
                    }
                }
                boxes.Add((annotation.ClassId, box));
            }
        }
        if (tiny) issues.Add(new(image, T("目标外接框短边小于 4 像素", "Object bounds under 4 px on one side"), Rule: "tiny"));
        if (overlap) issues.Add(new(image, T("同类目标外接框高度重叠，检查是否重复标注", "Same-class bounds overlap heavily. Check for duplicate labels."), Rule: "overlap"));
    }

    private static Fingerprint Analyze(ProjectImage image, BitmapSource bitmap, List<QualityIssue> issues)
    {
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        double ratio = Math.Min(1, 320d / Math.Max(width, height));
        var scaled = new TransformedBitmap(bitmap, new ScaleTransform(Math.Max(1d / width, ratio), Math.Max(1d / height, ratio)));
        int w = scaled.PixelWidth, h = scaled.PixelHeight;
        var pixels = new byte[w * h * 4];
        scaled.CopyPixels(pixels, w * 4, 0);
        var gray = new int[w * h];
        for (int i = 0; i < gray.Length; i++) gray[i] = (pixels[4 * i] * 29 + pixels[4 * i + 1] * 150 + pixels[4 * i + 2] * 77) >> 8;
        if (Math.Min(w, h) >= 32)
        {
            double energy = 0;
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    int k = y * w + x;
                    int lap = gray[k - 1] + gray[k + 1] + gray[k - w] + gray[k + w] - 4 * gray[k];
                    energy += lap * lap;
                }
            if (energy / ((w - 2) * (h - 2)) < 30) issues.Add(new(image, T("疑似模糊或画面细节偏少", "Possibly blurred or low detail"), Rule: "blur"));
        }
        ulong hash = 0;
        byte[] colors = new byte[8 * 8 * 3];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                int k = ((2 * y + 1) * h / 16) * w + (2 * x + 1) * w / 18;
                if (gray[k] > gray[k - (2 * x + 1) * w / 18 + (2 * x + 3) * w / 18]) hash |= 1UL << (8 * y + x);
                Array.Copy(pixels, k * 4, colors, (8 * y + x) * 3, 3);
            }
        return new(image, hash, colors);
    }

    private static ProjectImage? FindSimilar(Fingerprint fp, Dictionary<(int, ushort), List<Fingerprint>> bands)
    {
        ProjectImage? match = null;
        for (int i = 0; i < 4; i++)
        {
            var key = (i, (ushort)(fp.Hash >> (16 * i)));
            if (!bands.TryGetValue(key, out var bucket)) bands[key] = bucket = [];
            foreach (var other in bucket)
            {
                if (match != null || BitOperations.PopCount(fp.Hash ^ other.Hash) > 3) continue;
                if (Math.Abs(fp.Image.Width * (double)other.Image.Height / (fp.Image.Height * (double)other.Image.Width) - 1) > .05) continue;
                int distance = 0;
                for (int j = 0; j < fp.Colors.Length; j++) distance += Math.Abs(fp.Colors[j] - other.Colors[j]);
                if (distance <= 12 * fp.Colors.Length) { match = other.Image; break; }
            }
            if (bucket.Count == 64) bucket.RemoveAt(0);
            bucket.Add(fp);
        }
        return match;
    }
}
