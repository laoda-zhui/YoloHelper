using System.Windows;
using System.Windows.Controls;
using YoloStudio.Data;

namespace YoloStudio.Annotation;

public partial class AnnotationView
{
    private QualityIssue[] snapshot = [];
    private QualityIssue[] queue = [];
    private QualityIssue? currentIssue;
    private bool syncingReview;
    internal bool ReviewActive => ReviewBar.Visibility == Visibility.Visible;
    internal event Action? RecheckRequested;

    internal void SetFindings(QualityReport report, QualityIssue? selected, ProjectImage? target, bool open)
    {
        EndReview();
        if (project == null) return;
        snapshot = report.Issues.Where(i => i.Image != null).ToArray();
        RefreshReviewImages(project.Images);
        UpdateMarkers();
        if (!open || queue.Length == 0) return;
        RegularNavigation.Visibility = Visibility.Collapsed;
        ReviewBar.Visibility = Visibility.Visible;
        var issue = selected ?? queue.FirstOrDefault(i => Involves(i, image)) ?? queue[0];
        Locate(issue, target ?? (Involves(issue, image) ? image : issue.Image));
        if (IsVisible) ReviewList.Focus();
    }

    private static bool Involves(QualityIssue? issue, ProjectImage? item) =>
        issue != null && item != null && (issue.Image == item || issue.Related == item);

    internal void EndReview()
    {
        snapshot = queue = [];
        currentIssue = null;
        UpdateMarkers();
        ExitReview();
    }

    private void ExitReview()
    {
        RegularNavigation.Visibility = Visibility.Visible;
        ReviewBar.Visibility = Visibility.Collapsed;
        ReviewList.ItemsSource = null;
        currentIssue = null;
    }

    private void RefreshReviewImages(IReadOnlyList<ProjectImage> images)
    {
        if (snapshot.Length == 0) return;
        var available = images.ToHashSet();
        queue = snapshot.Where(i => project != null && !i.IsIgnored(project) && available.Contains(i.Image!) && (i.Related == null || available.Contains(i.Related))).ToArray();
        syncingReview = true;
        ReviewList.ItemsSource = queue;
        syncingReview = false;
        if (currentIssue != null && !queue.Contains(currentIssue))
        {
            int previous = Array.IndexOf(snapshot, currentIssue);
            var retained = queue.ToHashSet();
            currentIssue = snapshot.Skip(previous + 1).FirstOrDefault(retained.Contains) ?? queue.LastOrDefault();
        }
        SyncReview();
    }

    private void UpdateMarkers()
    {
        var byImage = new Dictionary<ProjectImage, List<QualityIssue>>();
        foreach (var issue in queue)
        {
            Add(issue.Image!, issue);
            if (issue.Related != null) Add(issue.Related, issue);
        }
        void Add(ProjectImage item, QualityIssue issue)
        {
            if (!byImage.TryGetValue(item, out var list)) byImage[item] = list = [];
            list.Add(issue);
        }
        if (ImageList.ItemsSource is System.Windows.Data.ListCollectionView { SourceCollection: List<ImageRow> rows })
            foreach (var row in rows) row.SetMarker(byImage.GetValueOrDefault(row.Image));
    }

    private void SyncReview()
    {
        if (!ReviewActive) return;
        if (!Involves(currentIssue, image) && project?.Images.Contains(image!) == true)
            currentIssue = queue.FirstOrDefault(i => Involves(i, image)) ?? currentIssue;
        currentIssue ??= queue.FirstOrDefault();
        int index = Array.IndexOf(queue, currentIssue);
        syncingReview = true;
        ReviewList.SelectedIndex = index;
        syncingReview = false;
        ReviewPosition.Text = T("问题列表", "Issues") + $"  {index + 1} / {queue.Length}";
        ReviewPrev.IsEnabled = index > 0;
        ReviewNext.IsEnabled = index + 1 < queue.Length;
        ReviewList.ToolTip = currentIssue?.Title;
        IgnoreCurrent.IsEnabled = currentIssue?.Key != null && Involves(currentIssue, image);
        IgnoreCurrent.ToolTip = currentIssue?.Blocking == true ? T("需修复项不能忽略", "Required fixes cannot be ignored") :
            T("忽略此条提醒。可在检查报告的「已忽略」中恢复。", "Ignore this finding. Restore it under Ignored in the report.");
        ReviewEmpty.Visibility = currentIssue == null ? Visibility.Visible : Visibility.Collapsed;
        SetLink(FirstImage, FirstName, currentIssue?.Image, "1");
        SetLink(SecondImage, SecondName, currentIssue?.Related, "2");
    }

    private void SetLink(Button button, TextBlock label, ProjectImage? item, string prefix)
    {
        button.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        if (item == null) return;
        button.Style = (Style)FindResource("ReviewAction");
        button.SetResourceReference(BackgroundProperty, item == image ? "AccentSurface" : "Canvas");
        button.SetResourceReference(ForegroundProperty, item == image ? "Accent" : "Ink");
        button.SetResourceReference(BorderBrushProperty, item == image ? "Accent" : "Rule");
        button.Tag = item == image ? "\uE73E" : "\uEB9F";
        Grid.SetColumnSpan(FirstImage, currentIssue?.Related == null ? 2 : 1);
        label.Text = prefix + " · " + QualityIssue.FileName(item);
        button.ToolTip = label.Text;
    }

    private void Locate(QualityIssue issue, ProjectImage? target)
    {
        if (target == null || project?.Images.Contains(target) != true) return;
        if (target != image) ShowImage(target);
        else
        {
            RefreshLists(preserveImageSelection: false);
            if (ImageList.SelectedItem != null) ImageList.ScrollIntoView(ImageList.SelectedItem);
        }
        if (image == target) currentIssue = issue;
        SyncReview();
    }

    private ProjectImage? ReviewAfterRemoval() => ReviewActive ? currentIssue?.Image : null;

    private void MoveReview(int offset)
    {
        int next = ReviewList.SelectedIndex + offset;
        if (next >= 0 && next < queue.Length) Locate(queue[next], queue[next].Image);
    }

    private void ReviewSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!syncingReview && ReviewActive && ReviewList.SelectedItem is QualityIssue issue)
            Locate(issue, issue.Image);
    }

    private void LocateImage(object sender, RoutedEventArgs e)
    {
        if (currentIssue != null) Locate(currentIssue, sender == FirstImage ? currentIssue.Image : currentIssue.Related);
    }

    private void IgnoreCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (project == null || currentIssue == null || !Involves(currentIssue, image) ||
            !currentIssue.TrySetIgnored(project, true, Window.GetWindow(this))) return;
        int index = ReviewList.SelectedIndex;
        RefreshReviewImages(project.Images);
        UpdateMarkers();
        if (queue.Length > 0)
        {
            var next = queue[Math.Clamp(index, 0, queue.Length - 1)];
            Locate(next, next.Image);
        }
    }

    private void OnRecheck(object sender, RoutedEventArgs e) => RecheckRequested?.Invoke();
    private void OnExitReview(object sender, RoutedEventArgs e) => ExitReview();
}
