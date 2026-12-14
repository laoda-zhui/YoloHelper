using System.Windows;
using YoloStudio.Services;
using YoloStudio.Data;

namespace YoloStudio.Annotation;

public partial class AnnotationView
{
    private Dictionary<ProjectImage, AutoAnnotationResult> batch = [];
    private ProjectImage? reviewing;
    internal ProjectImage[] SelectedImages => ImageList.SelectedItems.OfType<ImageRow>().Select(r => r.Image).ToArray();

    private void UpdateProgress()
    {
        var total = project?.Images.Count ?? 0;
        var done = project?.Images.Count(i => i.IsNegative || i.Annotations.Count > 0) ?? 0;
        LabelProgress.Text = T($"已完成 {done}/{total} · 待标注 {total - done} · 数字 1–9 切换类别",
            $"Done {done}/{total} · Pending {total - done} · 1–9 select class");
        NextBatch.Visibility = batch.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NextBatch.Content = T($"继续审核 ({batch.Count})", $"Review ({batch.Count})");
    }

    internal bool PrepareTools() => ConfirmDiscardDraft() && ConfirmDiscardAutoCandidates();
    internal bool HasBatch => batch.Count > 0;

    internal void ReviewBatch(Dictionary<ProjectImage, AutoAnnotationResult> results)
    {
        ResetDraft();
        ClearAutoAnnotations();
        EndReview();
        batch = results;
        NextCandidate();
    }

    private void NextBatch_Click(object sender, RoutedEventArgs e)
    {
        if (PrepareTools()) NextCandidate();
    }

    private void NextCandidate()
    {
        if (project == null) return;
        var valid = project.Images.ToHashSet();
        while (batch.Count > 0)
        {
            var (item, result) = batch.First();
            if (valid.Contains(item) && !item.IsNegative && item.Annotations.Count == 0)
            {
                LoadImage(item);
                if (bitmap != null && PreviewAutoAnnotations(result).Proposed > 0)
                {
                    reviewing = item;
                    break;
                }
            }
            batch.Remove(item);
        }
        UpdateProgress();
    }

    private void FinishCandidate(ProjectImage? item)
    {
        if (item == null) return;
        batch.Remove(item);
        reviewing = null;
        NextCandidate();
    }

    private void CopyPrevious_Click(object sender, RoutedEventArgs e) => CopyPrevious();

    internal void CopyPrevious()
    {
        if (project == null || bitmap == null || image is not { } current) return;
        int index = project.Images.IndexOf(current);
        if (index < 1 || current.IsNegative || current.Annotations.Count > 0 ||
            project.Images[index-1].Annotations.Count == 0)
        {
            Hint.Text = T("请在待标注图片上操作，并确保上一张已有标注。", "Choose a pending image preceded by a labeled one.");
            return;
        }
        var previous = project.Images[index-1];
        if (previous.Width != current.Width || previous.Height != current.Height)
        {
            Hint.Text = T("图片尺寸不同，未复制。", "Image sizes differ. Nothing copied.");
            return;
        }
        if (!PrepareAutoAnnotation()) return;
        var copies = previous.Annotations.Select(a => new ImageAnnotation
            { ClassId = a.ClassId, Points = [.. a.Points], Keypoints = [.. a.Keypoints] }).ToArray();
        if (CommitAnnotation(() => current.Annotations.AddRange(copies), () => current.Annotations.Clear()))
            Hint.Text = T("已复制上一张标注，请核对位置。Ctrl+Z 撤销。", "Copied labels. Check positions. Ctrl+Z to undo.");
    }

    internal bool ChangeClass(ProjectImage[] targets, int from, int to)
    {
        var labels = targets.SelectMany(i => i.Annotations).Where(a => a.ClassId == from).ToArray();
        if (labels.Length == 0 || from == to) return false;
        if (!Commit(() => Array.ForEach(labels, a => a.ClassId = to), () => Array.ForEach(labels, a => a.ClassId = from))) return false;
        foreach (var item in targets) annotationHistory.Remove(item);
        LoadImage(image);
        return true;
    }

    internal bool RestoreLabels(AnnotationProject backup)
    {
        if (project is not { } p || backup.Task != p.Task || !backup.KeypointNames.SequenceEqual(p.KeypointNames))
            throw new InvalidDataException(T("备份任务或关键点模板不匹配。", "Backup task or keypoints do not match."));
        var map = backup.Images.ToDictionary(i => i.Id);
        var changes = p.Images.Where(i => map.ContainsKey(i.Id)).Select(i =>
            (Item:i, Old:i.Annotations, Negative:i.IsNegative, Saved:map[i.Id])).ToArray();
        var ids = p.Categories.Select(c => c.Id).ToHashSet();
        var needed = changes.SelectMany(c => c.Saved.Annotations).Select(a => a.ClassId).ToHashSet();
        var extra = backup.Categories.Where(c => needed.Contains(c.Id) && !ids.Contains(c.Id)).ToArray();
        if (changes.Length == 0 || extra.Any(c => p.Categories.Any(k => k.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase))) ||
            !needed.IsSubsetOf(backup.Categories.Select(c => c.Id)) ||
            changes.Any(c => c.Item.Width != c.Saved.Width || c.Item.Height != c.Saved.Height))
            throw new InvalidDataException(T("没有匹配图片或类别冲突。", "No matching images or conflicting classes."));
        foreach (var item in changes)
            foreach (var label in item.Saved.Annotations) DatasetExporter.FormatLabel(p, item.Item, label, 0);
        if (!Commit(() =>
        {
            p.Categories.AddRange(extra);
            foreach (var c in changes) { c.Item.Annotations = c.Saved.Annotations; c.Item.IsNegative = c.Saved.IsNegative; }
        }, () =>
        {
            foreach (var c in extra) p.Categories.Remove(c);
            foreach (var c in changes) { c.Item.Annotations = c.Old; c.Item.IsNegative = c.Negative; }
        })) return false;
        annotationHistory.Clear();
        hiddenAnnotations.Clear();
        batch.Clear();
        EndReview();
        LoadImage(image);
        return true;
    }
}
