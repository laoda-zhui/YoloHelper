using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YoloStudio.Data;
using YoloStudio.Services;
using static YoloStudio.Annotation.AnnotationGeometry;

namespace YoloStudio.Annotation;

internal sealed record AutoAnnotationReview(int Proposed, int Skipped);

public partial class AnnotationView
{
    private sealed class AutoCandidate(string name, double? score, ImageAnnotation annotation)
    {
        public string Name { get; } = name;
        public string Caption => score is { } confidence ? $"{Name} · {confidence.ToString("P0", CultureInfo.CurrentCulture)}" : Name;
        public ImageAnnotation Shape { get; } = annotation;
        public bool Accepted { get; set; } = true;
    }

    private static readonly string[] CocoNames =
    ["nose", "left_eye", "right_eye", "left_ear", "right_ear", "left_shoulder", "right_shoulder", "left_elbow", "right_elbow",
        "left_wrist", "right_wrist", "left_hip", "right_hip", "left_knee", "right_knee", "left_ankle", "right_ankle"];
    private readonly List<AutoCandidate> autoCandidates = [];
    private string? autoRegionClass;
    private string? autoStrokeClass;
    private readonly List<Point> autoStrokePoints = [];
    internal ProjectImage? CurrentImage => bitmap is null ? null : image;
    internal string? CurrentClassName => (ClassList.SelectedItem as LabelCategory)?.Name;
    internal event EventHandler? CurrentImageChanged;
    internal event Action<string, Rect>? AutoRegionSelected;
    internal event Action<string, IReadOnlyList<Point>>? AutoStrokeSelected;

    internal bool PrepareAutoAnnotation()
    {
        if (CurrentImage is null || !ConfirmDiscardDraft() || !ConfirmDiscardAutoCandidates()) return false;
        ResetDraft();
        ClearAutoAnnotations();
        return true;
    }

    private bool ConfirmDiscardAutoCandidates() => autoCandidates.Count == 0 ||
        Confirm(T("自动标注候选还未应用。要丢弃这些候选吗？", "Discard the unapplied auto-label suggestions?"));

    internal void BeginAutoRegion(string name)
    {
        SetMode(false);
        autoRegionClass = name;
        Hint.Text = T($"拖出一个矩形框住“{name}”，松开后自动生成轮廓。按 Esc 取消。",
            $"Drag a box around “{name}” and release to generate its outline. Press Esc to cancel.");
        Surface.Focus();
    }

    internal void BeginAutoStroke(string name)
    {
        SetMode(false);
        autoStrokeClass = name;
        Hint.Text = AutoStrokeHint();
        Surface.Focus();
    }

    internal void CancelAutoGesture()
    {
        ResetDraft();
        Hint.Text = T("请打开「自动标注」并重新加载模型。", "Open Auto-label and load the model again.");
    }

    internal void EndAutoStroke()
    {
        autoStrokeClass = null;
        if (autoStrokePoints.Count == 0) return;
        autoStrokePoints.Clear();
        Surface.ReleaseMouseCapture();
        Surface.InvalidateVisual();
    }

    private string AutoStrokeHint() => T($"在“{autoStrokeClass}”内部点一下或画一小段线，松开后生成候选。按 Esc 退出。",
        $"Click or draw a short line inside “{autoStrokeClass}” and release to suggest a label. Press Esc to exit.");

    private void AddAutoStrokePoint(Point point, bool finish = false)
    {
        if (image is not { } target) return;
        point = new Point(Math.Clamp(point.X, 0, target.Width - 1), Math.Clamp(point.Y, 0, target.Height - 1));
        if (autoStrokePoints.Count > 0 && (point == autoStrokePoints[^1] ||
            (!finish || autoStrokePoints.Count == 1) && (point - autoStrokePoints[^1]).Length * zoom < 3)) return;
        if (autoStrokePoints.Count == 512)
        {
            for (int index = 1; index < 256; index++) autoStrokePoints[index] = autoStrokePoints[index * 2];
            autoStrokePoints.RemoveRange(256, 256);
        }
        autoStrokePoints.Add(point);
        Surface.InvalidateVisual();
    }

    private void DrawAutoStroke(DrawingContext context)
    {
        var pen = new Pen(Brushes.DeepSkyBlue, 3);
        var previous = new Point(autoStrokePoints[0].X * zoom, autoStrokePoints[0].Y * zoom);
        context.DrawEllipse(pen.Brush, new Pen(Brushes.White, 1), previous, 4, 4);
        foreach (Point point in autoStrokePoints.Skip(1))
        {
            var next = new Point(point.X * zoom, point.Y * zoom);
            context.DrawLine(pen, previous, next);
            previous = next;
        }
    }

    internal AutoAnnotationReview PreviewAutoAnnotations(AutoAnnotationResult result)
    {
        if (image is null || project is null || result.Width != image.Width || result.Height != image.Height)
            throw new InvalidOperationException(T("自动标注结果的尺寸与当前图片不一致。",
                "The auto-label result dimensions do not match the current image."));

        ClearAutoAnnotations();
        var skipped = 0;
        foreach (var proposal in result.Shapes)
        {
            var name = proposal.ClassName?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 80 || name.Any(char.IsControl) ||
                !double.IsFinite(proposal.Score) || proposal.Score is < 0 or > 1 ||
                !TryCreateAutoShape(proposal, out var annotation) || AlreadyLabeled(name, annotation))
            {
                skipped++;
                continue;
            }
            autoCandidates.Add(new AutoCandidate(name, result.IsRegion ? null : proposal.Score, annotation));
        }
        AutoCandidatesList.ItemsSource = autoCandidates.ToArray();
        AutoReviewPanel.Visibility = autoCandidates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCandidateCount();
        Hint.Text = autoCandidates.Count > 0 ? (result.IsRegion && autoStrokeClass is not null
            ? T("橙色虚线为自动标注候选。按 Enter 应用，或在右侧丢弃候选后重划。",
                "The orange dashed outline is the suggestion. Press Enter to apply it, or discard it in the right panel and redraw.")
            : T("橙色虚线为自动标注候选。取消勾选错误项，再应用并保存。",
                "Orange dashed outlines mark auto-label suggestions. Clear any incorrect results, then apply your selection.")) :
            skipped > 0 ? T("没有可应用的新候选。结果与已有标注重叠，或类别、轮廓、关键点模板不符合当前项目。",
                "No new suggestions to apply. Results overlapped existing annotations or had incompatible classes, outlines, or keypoints.") :
            result.IsRegion && autoStrokeClass is not null
                ? T("没有找到目标。请换到同一目标的另一处轮廓内，点一下或画一小段线。",
                    "No object found. Click or draw a short line in another part of the same object.") :
            T("没有找到目标。可降低置信度、换一个英文提示词或选择其他权重。",
                "No objects found. Try a lower confidence threshold, a different English prompt, or other model weights.");
        Surface.InvalidateVisual();
        return new AutoAnnotationReview(autoCandidates.Count, skipped);
    }

    private bool TryCreateAutoShape(AutoAnnotationShape proposal, out ImageAnnotation annotation)
    {
        annotation = new ImageAnnotation();
        if (image is null || project is null || proposal.Points is null ||
            proposal.Points.Any(point => point is not { Length: 2 } || !point.All(double.IsFinite))) return false;

        var count = proposal.Points.Length;
        if (project.Task == YoloTask.Obb && count != 4 || project.Task == YoloTask.Segment && count is < 3 or > 512 ||
            project.Task is YoloTask.Pose or YoloTask.Detect && count != 2) return false;

        annotation.Points = proposal.Points.Select(point => new LabelPoint(point[0], point[1])).ToList();
        if (project.Task == YoloTask.Obb)
        {
            var a = ToPoint(annotation.Points[0]); var b = ToPoint(annotation.Points[1]);
            var c = ToPoint(annotation.Points[2]); var d = ToPoint(annotation.Points[3]);
            var scale = (b - a).Length * (c - b).Length;
            if (scale < 1 || Math.Abs(Vector.Multiply(b - a, c - b)) > 0.001 * scale ||
                Math.Abs(a.X + c.X - b.X - d.X) >= 0.01 || Math.Abs(a.Y + c.Y - b.Y - d.Y) >= 0.01) return false;
        }
        if (project.Task == YoloTask.Pose)
        {
            var names = proposal.KeypointNames ?? [];
            var defaultTemplate = project.KeypointNames.SequenceEqual(ProjectStore.CocoKeypointNames);
            var matching = names.SequenceEqual(project.KeypointNames, StringComparer.OrdinalIgnoreCase) ||
                defaultTemplate && (names.Length == 0 || names.SequenceEqual(CocoNames, StringComparer.OrdinalIgnoreCase));
            if (!matching || proposal.Keypoints is null || proposal.Keypoints.Length != project.KeypointNames.Count ||
                proposal.Keypoints.Any(point => point is not { Length: 3 } || !point.All(double.IsFinite) || point[2] is not (0 or 1 or 2))) return false;
            annotation.Keypoints = proposal.Keypoints.Select(point => new PosePoint(point[0], point[1], (int)point[2])).ToList();
            if (annotation.Keypoints.All(point => point.Visibility == 0)) return false;
        }
        return IsValidShape(annotation);
    }

    private bool AlreadyLabeled(string name, ImageAnnotation annotation)
    {
        if (image is null || project is null) return false;
        var category = project.Categories.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (category is null) return false;
        return image.Annotations.Any(existing => existing.ClassId == category.Id &&
            (project.Task == YoloTask.Detect ? Overlap(Bounds(existing.Points), Bounds(annotation.Points)) >= 0.90 :
                existing.Points.Count == annotation.Points.Count && existing.Points.Zip(annotation.Points).All(pair =>
                    (ToPoint(pair.First) - ToPoint(pair.Second)).Length <= 0.5)));
    }

    private static double Overlap(Rect a, Rect b)
    {
        var intersection = Rect.Intersect(a, b);
        if (intersection.IsEmpty) return 0;
        var common = intersection.Width * intersection.Height;
        return common / (a.Width * a.Height + b.Width * b.Height - common);
    }

    private void OnCandidateChecked(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: AutoCandidate item } checkbox) item.Accepted = checkbox.IsChecked == true;
        UpdateCandidateCount();
        Surface.InvalidateVisual();
    }

    private void UpdateCandidateCount()
    {
        var accepted = autoCandidates.Count(item => item.Accepted);
        ApplyAutoCandidates.IsEnabled = accepted > 0;
        AutoReviewCount.Text = T($"自动标注候选 · 已选 {accepted} / {autoCandidates.Count}",
            $"Auto-label suggestions · {accepted} of {autoCandidates.Count} selected");
    }

    private void OnApplyAutoCandidates(object sender, RoutedEventArgs e) => ApplyAutoAnnotations();
    private void OnDiscardAutoCandidates(object sender, RoutedEventArgs e)
    {
        var batchItem = reviewing;
        ClearAutoAnnotations();
        Hint.Text = AutoReviewHint(T("已丢弃自动标注候选。", "Auto-label suggestions discarded."));
        FinishCandidate(batchItem);
    }

    private string AutoReviewHint(string message) => autoStrokeClass is null ? message : $"{message} {AutoStrokeHint()}";

    private void ApplyAutoAnnotations()
    {
        if (image is not { } current || project is not { } currentProject || !ConfirmDiscardDraft()) return;
        if (autoStrokePoints.Count > 0) return;
        var strokeClass = autoStrokeClass;
        ResetDraft();
        autoStrokeClass = strokeClass;
        var accepted = autoCandidates.Where(item => item.Accepted && !AlreadyLabeled(item.Name, item.Shape)).ToArray();
        if (accepted.Length == 0)
        {
            ClearAutoAnnotations();
            Hint.Text = AutoReviewHint(T("没有要保存的新候选。", "No new suggestions to save."));
            return;
        }

        var newCategories = new List<LabelCategory>();
        foreach (var item in accepted)
        {
            var category = currentProject.Categories.FirstOrDefault(entry => string.Equals(entry.Name, item.Name, StringComparison.OrdinalIgnoreCase));
            if (category is null)
            {
                category = currentProject.AddCategory(item.Name);
                newCategories.Add(category);
            }
            item.Shape.ClassId = category.Id;
        }
        var shapes = accepted.Select(item => item.Shape).ToArray();
        var wasNegative = current.IsNegative;
        if (!CommitAnnotation(() =>
        {
            current.Annotations.AddRange(shapes);
            current.IsNegative = false;
        }, () =>
        {
            foreach (var shape in shapes) current.Annotations.Remove(shape);
            current.IsNegative = wasNegative;
        }))
        {
            foreach (var category in newCategories) currentProject.Categories.Remove(category);
            RefreshLists();
            return;
        }
        var batchItem = reviewing;
        ClearAutoAnnotations();
        Hint.Text = AutoReviewHint(T($"已应用并保存 {shapes.Length} 个候选，按 Ctrl+Z 可撤销本次操作。",
            $"Applied and saved {shapes.Length} suggestion(s). Press Ctrl+Z to undo."));
        FinishCandidate(batchItem);
    }

    private void ClearAutoAnnotations()
    {
        reviewing = null;
        autoCandidates.Clear();
        AutoCandidatesList.ItemsSource = null;
        AutoReviewPanel.Visibility = Visibility.Collapsed;
        Surface.InvalidateVisual();
    }
}
