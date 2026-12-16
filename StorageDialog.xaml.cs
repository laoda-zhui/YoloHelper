using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using YoloStudio.Data;
using YoloStudio.Services;
using static YoloStudio.Services.WorkspaceStorage;

namespace YoloStudio;

internal partial class StorageDialog : DialogWindow
{
    private readonly string root;
    private CancellationTokenSource? running;
    private Usage? usage;
    private List<PredictionHistory.Batch> history = [];
    internal AnnotationProject? Restored { get; private set; }

    internal StorageDialog(string root, IReadOnlyList<AnnotationProject> projects, AnnotationProject? project, StudioSettings? settings = null)
    {
        InitializeComponent();
        this.root = root;
        MaxWidth = SystemParameters.WorkArea.Width;
        Empty.Visibility = projects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BackupTab.Checked += (_, _) =>
        {
            Status.Text = "";
            Dispatcher.InvokeAsync(() => { if (ProjectList.SelectedItem != null) ProjectList.ScrollIntoView(ProjectList.SelectedItem); });
        };
        StorageTab.Checked += (_, _) => { if (IsLoaded) Refresh_Click(this, new()); };
        settings ??= new StudioSettings();
        Retention.ItemsSource = new[] { T("永久保留", "Keep forever"), T("7 天", "7 days"), T("30 天", "30 days") };
        int Index() => settings.Days(root) switch { 7 => 1, 30 => 2, _ => 0 };
        Retention.SelectedIndex = Index();
        Retention.SelectionChanged += (_, _) =>
        {
            if (Retention.SelectedIndex == Index()) return;
            if (Retention.SelectedIndex < 0) { Retention.SelectedIndex = Index(); return; }
            int days = Retention.SelectedIndex switch { 1 => 7, 2 => 30, _ => 0 };
            if (days > 0 && !MessageDialog.Confirm(this, T("开启自动清理", "Enable automatic cleanup"),
                T($"每次启动时，永久删除当前工作目录及其项目中超过 {days} 天的旧版自动单图结果。保留手动导出和来源不明的文件。",
                  $"On startup, permanently remove legacy automatic image results older than {days} days in this workspace and its projects. Manual exports and unidentified files are kept."),
                T("开启", "Enable"))) { Retention.SelectedIndex = Index(); return; }
            int previous = settings.Days(root);
            settings.HistoryRetention[root] = days;
            try { settings.Save(); Status.Text = T("保留设置已保存", "Retention saved"); }
            catch (Exception ex)
            {
                settings.HistoryRetention[root] = previous;
                Retention.SelectedIndex = Index();
                MessageDialog.ShowNotice(this, T("保存失败", "Save failed"), ex.Message, true);
            }
        };
        ProjectList.ItemsSource = projects;
        ProjectList.SelectionChanged += (_, _) => Backup.IsEnabled = ProjectList.SelectedItem != null;
        ProjectList.SelectedItem = project ?? projects.FirstOrDefault();
        Backup.IsEnabled = ProjectList.SelectedItem != null;
        if (ProjectList.SelectedItem != null) ProjectList.ScrollIntoView(ProjectList.SelectedItem);
        Clean.IsEnabled = false;
        ProjectTitle.Text = T($"选择备份项目 · {projects.Count}", $"Select project to back up · {projects.Count}");
        Loaded += (_, _) => { if (StorageTab.IsChecked == true) Refresh_Click(this, new()); };
        Closing += (_, e) =>
        {
            if (running == null) return;
            running.Cancel();
            e.Cancel = true;
        };
    }

    private async Task Run(string title, Func<CancellationToken, Task<string>> action)
    {
        if (running != null) return;
        using var source = new CancellationTokenSource();
        running = source;
        Actions.IsEnabled = false;
        Dismiss.Content = T("取消", "Cancel");
        Status.Text = title;
        Indicator.Visibility = Visibility.Visible;
        Indicator.IsIndeterminate = true;
        Indicator.Value = 0;
        try { Status.Text = await action(source.Token); }
        catch (OperationCanceledException) { Status.Text = T("已取消，请刷新统计。", "Canceled. Refresh usage to update totals."); }
        catch (Exception ex)
        {
            Status.Text = T("操作未完成", "Operation incomplete");
            MessageDialog.ShowNotice(this, title, ex.Message, true);
        }
        finally
        {
            Actions.IsEnabled = true;
            Indicator.Visibility = Visibility.Collapsed;
            Dismiss.Content = T("关闭", "Close");
            running = null;
        }
        if (Restored != null) DialogResult = true;
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        usage = await Task.Run(() => Scan(root, ct), ct);
        long total = usage.Bytes.Sum();
        Total.Text = T($"工作目录占用 · {Size(total)}", $"Workspace · {Size(total)}");
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace;
        bool low = free < 5L * 1024 * 1024 * 1024;
        Disk.SetResourceReference(TextBlock.ForegroundProperty, low ? "Danger" : "Muted");
        Disk.Text = T($"{root}  ·  可用 {Size(free)}", $"{root}  ·  {Size(free)} free") +
            (low ? T("  ·  空间不足，建议先清理", "  ·  Low disk space") : "");
        string[] names = [T("运行环境", "Environment"), T("缓存与临时文件", "Cache and temp"),
            T("项目与训练数据", "Projects and runs"), T("模型权重", "Model weights"), T("其他文件", "Other files"), T("识别结果", "Predictions")];
        Bars.Children.Clear();
        Segments.Children.Clear();
        Segments.ColumnDefinitions.Clear();
        string[] colors = ["#415BD5", "#ECA54A", "#20A799", "#8A70D6", "#94A3B8", "#3599DB"];
        for (int i = 0; i < names.Length; i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
            Segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((double)usage.Bytes[i] / Math.Max(1, total), GridUnitType.Star) });
            var segment = new Border { Background = brush, ToolTip = $"{names[i]} · {Size(usage.Bytes[i])}" };
            Grid.SetColumn(segment, i);
            Segments.Children.Add(segment);
            var row = new DockPanel { Margin = new(i % 2 * 18, 4, (1 - i % 2) * 18, 4) };
            row.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new(5), Background = brush, Margin = new(0,0,9,0) });
            var amount = new TextBlock { Text = Size(usage.Bytes[i]), FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(amount, Dock.Right);
            row.Children.Add(amount);
            row.Children.Add(new TextBlock { Text = names[i], Foreground = (Brush)FindResource("Muted") });
            Bars.Children.Add(row);
        }
        history = await Task.Run(() => PredictionHistory.Find(root, ct), ct);
        ClearHistory.IsEnabled = history.Count > 0;
        var available = Size(history.Sum(b => b.Size));
        HistorySummary.Text = T($"可清理 {history.Count} 组 · {available}。仅含旧版自动保存的单图结果。",
            $"{history.Count} sets · {available}. Legacy automatic image results only.");
        Clean.IsEnabled = usage.Files.Count > 0;
        var size = Size(usage.Files.Sum(f => f.Size));
        Reclaim.Text = T($"可清理 {usage.Files.Count} 个文件 · {size}。含自动安装包和超过 7 天的任务文件。",
            $"{usage.Files.Count} files · {size}. Installers and task files over 7 days old.");
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) =>
        await Run(T("正在统计…", "Scanning…"), async ct =>
        {
            await ScanAsync(ct);
            return usage!.Skipped == 0 ? T("统计完成", "Scan complete") :
                T($"跳过 {usage.Skipped} 个链接或无法读取的位置", $"Skipped {usage.Skipped} links or inaccessible locations");
        });

    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var bytes = Size(history.Sum(b => b.Size));
        if (history.Count == 0 || !MessageDialog.Confirm(this, T("清理历史识别结果", "Clear prediction history"),
            T($"永久删除当前工作目录和所有项目中的 {history.Count} 组旧版自动单图结果（{bytes}）？包括结果图和报告，不受保留时间限制。",
              $"Permanently remove all {history.Count} eligible legacy image and report sets ({bytes}) across this workspace, regardless of age?"),
            T("确认清理", "Clear"))) return;
        await Run(T("正在清理…", "Cleaning…"), async ct =>
        {
            int count = history.Count;
            int removed = await Task.Run(() => PredictionHistory.Remove(root, history, ct), ct);
            await ScanAsync(ct);
            return T($"已清理 {removed} 组，跳过 {count-removed} 组", $"Removed {removed} sets, skipped {count-removed}");
        });
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (usage is not { } current || !MessageDialog.Confirm(this, T("清理缓存", "Clean cache"),
            T($"永久删除 {current.Files.Count} 个候选文件？重新部署时可能需要下载。项目、运行环境和手动放入的离线安装包将保留。",
              $"Remove {current.Files.Count} eligible files permanently? Setup may download them again. Projects, environments and offline wheels are kept."),
            T("确认清理", "Clean"))) return;
        await Run(T("正在清理…", "Cleaning…"), async ct =>
        {
            Clean.IsEnabled = false;
            int count = await Task.Run(() => WorkspaceStorage.Clean(root, current.Files, ct), ct);
            await ScanAsync(ct);
            return T($"已清理 {count} 个，跳过 {current.Files.Count-count} 个", $"Removed {count}, skipped {current.Files.Count-count}");
        });
    }

    private Progress<int> Report(CancellationToken ct) => new(value =>
    {
        if (running?.Token != ct) return;
        Indicator.IsIndeterminate = false;
        Indicator.Value = value;
    });

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectList.SelectedItem is not AnnotationProject project) return;
        var picker = new SaveFileDialog { Filter = "YoloHelper (*.zip)|*.zip", FileName = $"{project.FolderName}-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = false };
        if (picker.ShowDialog(this) != true) return;
        await Run(T("正在备份…", "Backing up…"), async ct =>
        {
            var progress = Report(ct);
            await Task.Run(() => ProjectArchive.Save(project.DirectoryPath, picker.FileName, progress, ct), ct);
            return T($"已保存到 {picker.FileName}", $"Saved to {picker.FileName}");
        });
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "YoloHelper (*.zip)|*.zip" };
        if (picker.ShowDialog(this) != true) return;
        await Run(T("正在恢复并校验…", "Restoring and verifying…"), async ct =>
        {
            var progress = Report(ct);
            Restored = await Task.Run(() => ProjectArchive.Restore(root, picker.FileName, progress, ct), ct);
            return "";
        });
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();
}
