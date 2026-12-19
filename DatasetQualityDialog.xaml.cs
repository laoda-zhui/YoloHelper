using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using YoloStudio.Data;

namespace YoloStudio;

internal partial class DatasetQualityDialog : DialogWindow
{
    internal QualityIssue? SelectedIssue { get; private set; }
    internal ProjectImage? Target { get; private set; }
    internal QualityReport? Result { get; private set; }
    private readonly CancellationTokenSource stop = new();
    private bool showingIgnored;
    private bool scanning = true;

    internal DatasetQualityDialog(AnnotationProject project, bool training, bool recheck = false)
    {
        InitializeComponent();
        ReportTableLayout.Attach(Issues, 832);
        ReportTableLayout.Attach(Classes, 832);
        MaxWidth = SystemParameters.WorkArea.Width;
        Title += " · " + project.Name;
        Summary.Text = T("正在检查图片和标注…", "Checking images and labels…");
        Help.Text = T("检查在本机进行，不会修改原图或标注。", "This local check leaves images and annotations unchanged.");
        Bar.Maximum = project.Images.Count;
        Dismiss.Click += (_, _) => Close();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closing += (_, e) =>
        {
            if (!scanning) return;
            e.Cancel = true;
            stop.Cancel();
            Dismiss.IsEnabled = false;
            Summary.Text = T("正在取消…", "Cancelling…");
        };
        Closed += (_, _) => stop.Dispose();
        ToggleIgnored.Click += (_, _) => ShowIssues(!showingIgnored, 0);
        IgnoreIssue.Click += (_, _) =>
        {
            if (Result == null || Issues.SelectedItem is not QualityIssue issue ||
                !issue.TrySetIgnored(project, !showingIgnored, this)) return;
            int index = Issues.SelectedIndex;
            var from = showingIgnored ? Result.Ignored : Result.Issues;
            var to = showingIgnored ? Result.Issues : Result.Ignored;
            from.RemoveAll(i => i.Key == issue.Key);
            to.Add(issue);
            ShowIssues(showingIgnored && from.Count > 0, index);
        };
        Issues.SelectionChanged += (_, _) =>
        {
            var issue = Issues.SelectedItem as QualityIssue;
            IgnoreIssue.IsEnabled = issue?.Key != null;
            IgnoreIssue.ToolTip = issue?.Blocking == true ? T("需修复项不能忽略", "Required fixes cannot be ignored") :
                T("仅影响当前项目的这条提醒，不移除图片。", "Only this finding in this project is affected. Images are kept.");
            Edit.Visibility = !showingIgnored && issue?.Image != null ? Visibility.Visible : Visibility.Collapsed;
            Compare.Visibility = !showingIgnored && issue?.Related != null ? Visibility.Visible : Visibility.Collapsed;
        };
        Issues.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Issues, source) is DataGridRow row)
                Open((row.Item as QualityIssue)?.Image);
        };
        Edit.Click += (_, _) => Open((Issues.SelectedItem as QualityIssue)?.Image);
        Compare.Click += (_, _) => Open((Issues.SelectedItem as QualityIssue)?.Related);
        Proceed.Click += (_, _) => DialogResult = true;
        Loaded += async (_, _) => await ScanAsync(project, training, recheck);
    }

    private void Open(ProjectImage? image)
    {
        if (showingIgnored || image == null) return;
        SelectedIssue = Issues.SelectedItem as QualityIssue;
        Target = image;
        DialogResult = false;
    }

    private async Task ScanAsync(AnnotationProject project, bool training, bool recheck)
    {
        var ct = stop.Token;
        var progress = new Progress<int>(n =>
        {
            if (!scanning || ct.IsCancellationRequested) return;
            Bar.Value = n;
            Summary.Text = T("正在检查图片和标注", "Checking images and labels") + $"  {n} / {project.Images.Count}";
        });
        QualityReport result;
        try
        {
            result = await Task.Run(() => DatasetQuality.Scan(project, progress, ct), ct);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            scanning = false;
            Close();
            return;
        }
        catch (Exception ex)
        {
            Summary.Text = T("未能完成检查", "Check failed");
            Help.Text = ex.Message;
            return;
        }
        finally
        {
            scanning = false;
            Bar.Visibility = Visibility.Collapsed;
            Dismiss.Content = T("关闭", "Close");
            Dismiss.IsEnabled = true;
        }

        Result = result;
        if (training && !recheck && !result.NeedsReview)
        {
            DialogResult = true;
            return;
        }

        Summary.Text = T($"已标注 {result.Positive}   ·   负样本 {result.Negative}   ·   待标注 {result.Pending}",
            $"Labeled {result.Positive}   ·   Negative {result.Negative}   ·   Pending {result.Pending}");
        int required = result.Issues.Count(i => i.Blocking);
        Help.Text = required > 0
            ? T($"请先修复 {required} 项问题，再开始训练。", $"Fix {required} required findings before training.")
            : T("建议复核项不影响启动训练。待标注图片会跳过。", "Review findings are optional. Pending images are skipped during training.");
        if (required > 0) Help.Foreground = (Brush)FindResource("Danger");
        ShowIssues(false, Math.Max(0, result.Issues.FindIndex(i => i.Image != null)));
        Classes.ItemsSource = result.Counts;
        Report.Visibility = Visibility.Visible;
        if (training && !result.Blocked) Proceed.Visibility = Visibility.Visible;
    }

    private void ShowIssues(bool ignored, int index)
    {
        if (Result == null) return;
        showingIgnored = ignored;
        var list = ignored ? Result.Ignored : Result.Issues;
        ToggleIgnored.Content = ignored ? T("返回问题列表", "Back to issues") :
            T($"已忽略 ({Result.Ignored.Count})", $"Ignored ({Result.Ignored.Count})");
        ToggleIgnored.Visibility = Result.Ignored.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        IgnoreIssue.Tag = ignored ? "\uE7A7" : ReviewIcons.Ignore;
        ToggleIgnored.Tag = ignored ? "\uE72B" : "\uE81C";
        IgnoreIssue.Content = ignored ? T("恢复提醒", "Restore") : T("忽略此项", "Ignore issue");
        IgnoreIssue.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        IssueTitle.Text = ignored ? T($"已忽略 · {list.Count}", $"Ignored · {list.Count}") :
            list.Count == 0 ? T("没有待处理的图片问题", "No pending image issues") :
            T($"问题记录 · {list.Count}", $"Findings · {list.Count}");
        Issues.ItemsSource = null;
        Issues.ItemsSource = list;
        Issues.SelectedIndex = Math.Min(index, list.Count - 1);
        if (Issues.SelectedItem != null) Issues.ScrollIntoView(Issues.SelectedItem);
    }
}
