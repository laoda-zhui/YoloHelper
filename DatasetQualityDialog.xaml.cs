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
    private bool scanning = true;

    internal DatasetQualityDialog(AnnotationProject project, bool training, bool recheck = false)
    {
        InitializeComponent();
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
        Issues.SelectionChanged += (_, _) =>
        {
            var issue = Issues.SelectedItem as QualityIssue;
            Edit.Visibility = issue?.Image != null ? Visibility.Visible : Visibility.Collapsed;
            Compare.Visibility = issue?.Related != null ? Visibility.Visible : Visibility.Collapsed;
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
        if (image == null) return;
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
        IssueTitle.Text = result.Issues.Count == 0 ? T("图片和标注未发现问题", "No image or annotation issues found")
            : T($"问题记录 · {result.Issues.Count}   双击图片记录去标注", $"Findings · {result.Issues.Count}   Double-click an image row to annotate");
        Issues.ItemsSource = result.Issues;
        Classes.ItemsSource = result.Counts;
        Issues.SelectedItem = result.Issues.FirstOrDefault(i => i.Image != null) ?? result.Issues.FirstOrDefault();
        Report.Visibility = Visibility.Visible;
        if (training && !result.Blocked) Proceed.Visibility = Visibility.Visible;
    }
}
