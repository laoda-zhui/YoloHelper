using System.Windows;
using System.Windows.Controls;
using YoloStudio.Data;

namespace YoloStudio.Annotation;

public partial class AnnotationView
{
    private sealed record ReviewEntry(ProjectImage Image, string Title, string Details);
    private ReviewEntry[] snapshot = [];
    private ReviewEntry[] queue = [];
    private bool syncingReview;
    internal bool ReviewActive => snapshot.Length != 0;
    internal event Action? RecheckRequested;

    internal void BeginReview(QualityReport report, ProjectImage? target)
    {
        EndReview();
        if (project == null) return;
        snapshot = report.Issues.Where(i => i.Image != null).GroupBy(i => i.Image!)
            .Select(group => new ReviewEntry(group.Key, $"{group.First().Level} · {group.First().Name}",
                string.Join("  /  ", group.Select(i => i.Detail).Distinct()))).ToArray();
        if (!ReviewActive) return;
        RefreshReviewImages(project.Images);
        RegularNavigation.Visibility = Visibility.Collapsed;
        ReviewBar.Visibility = Visibility.Visible;
        if (target != null && project.Images.Contains(target))
        {
            if (target == image) RefreshLists(preserveImageSelection: false);
            else ShowImage(target);
        }
        else if (ReviewList.SelectedIndex < 0 && queue.Length > 0) ShowImage(queue[0].Image);
        SyncReview();
        if (IsVisible && ReviewList.SelectedIndex >= 0) ReviewList.Focus();
    }

    internal void EndReview()
    {
        snapshot = queue = [];
        RegularNavigation.Visibility = Visibility.Visible;
        ReviewBar.Visibility = Visibility.Collapsed;
        ReviewList.ItemsSource = null;
    }

    private void RefreshReviewImages(IReadOnlyList<ProjectImage> images)
    {
        if (!ReviewActive) return;
        var available = images.ToHashSet();
        queue = snapshot.Where(entry => available.Contains(entry.Image)).ToArray();
        syncingReview = true;
        ReviewList.ItemsSource = queue;
        SyncReview();
    }

    private void SyncReview()
    {
        if (!ReviewActive) return;
        int index = Array.FindIndex(queue, entry => entry.Image == image);
        syncingReview = true;
        ReviewList.SelectedIndex = index;
        syncingReview = false;
        ReviewPosition.Text = T("问题图片", "Review") + $"  {index + 1} / {queue.Length}";
        ReviewPrev.IsEnabled = index > 0;
        ReviewNext.IsEnabled = index + 1 < queue.Length;
        ReviewDetails.Text = index >= 0 ? T("上次检查 · ", "Last check · ") + queue[index].Details :
            queue.Length == 0 ? T("列表已空，请重新检查。", "No images left. Run the check again.") :
            T("当前图片不在问题列表中，按 D 回到列表。", "This image is outside the review list. Press D to return.");
    }

    private ProjectImage? ReviewAfterRemoval()
    {
        if (!ReviewActive || queue.Length == 0) return null;
        int index = Array.FindIndex(snapshot, entry => entry.Image == image);
        var remaining = queue.Select(entry => entry.Image).ToHashSet();
        return snapshot.Skip(index + 1).FirstOrDefault(entry => remaining.Contains(entry.Image))?.Image ?? queue[^1].Image;
    }

    private void MoveReview(int offset)
    {
        int next = ReviewList.SelectedIndex + offset;
        if (next >= 0 && next < queue.Length) ShowImage(queue[next].Image);
    }

    private void ReviewSelected(object sender, SelectionChangedEventArgs e)
    {
        if (syncingReview || !ReviewActive || ReviewList.SelectedItem is not ReviewEntry entry) return;
        ShowImage(entry.Image);
        SyncReview();
    }

    private void OnRecheck(object sender, RoutedEventArgs e) => RecheckRequested?.Invoke();
    private void OnExitReview(object sender, RoutedEventArgs e) => EndReview();
}
