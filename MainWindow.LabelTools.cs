using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using Microsoft.Win32;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private sealed class ToolsWindow : DialogWindow { }
    private void LabelTools_Click(object sender, RoutedEventArgs e)
    {
        if (project is not { } p || IsBusy || capturing) return;
        capturing = true;
        try { ShowLabelTools(p); }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { capturing = false; }
    }

    private void ShowLabelTools(AnnotationProject p)
    {
        var view = new StackPanel { Margin = new Thickness(20) };
        var dialog = new ToolsWindow { Owner = this, Title = T("标注工具", "Label tools") + " · " + p.Name,
            Width = 600, SizeToContent = SizeToContent.Height, Content = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        var modes = new ListBox { ItemsSource = new[] { T("批量预标注", "Pre-label"), T("视频抽帧", "Video frames"),
            T("批量修改类别", "Replace class"), T("恢复标注", "Restore") }, BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent, ItemContainerStyle = (Style)FindResource("SettingsSectionItem") };
        var tabs = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.UniformGrid));
        tabs.SetValue(System.Windows.Controls.Primitives.UniformGrid.RowsProperty, 1);
        modes.ItemsPanel = new ItemsPanelTemplate(tabs);
        view.Children.Add(modes);
        var form = new StackPanel();
        view.Children.Add(new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0,12,0,12), Child = form });
        var hint = new TextBlock { Style = (Style)FindResource("Hint"), Margin = new Thickness(0,0,0,10) };
        view.Children.Add(hint);
        var bar = new ProgressBar { IsIndeterminate = true, Height = 5, Visibility = Visibility.Collapsed, Margin = new Thickness(0,0,0,12) };
        view.Children.Add(bar);
        var go = new Button { Style = (Style)FindResource("PrimaryButton") };
        var cancel = new Button { Content = T("关闭", "Close"), Margin = new Thickness(0,0,8,0) };
        view.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, go } });
        var initial = annotation.SelectedImages;
        var pendingImages = p.Images.Where(i => !i.IsNegative && i.Annotations.Count == 0).ToArray();
        var labeledImages = p.Images.Where(i => i.Annotations.Count > 0).ToArray();
        var chosen = new[] { initial.Intersect(pendingImages).ToArray(), initial.Intersect(labeledImages).ToArray() };
        bool[] custom = [initial.Length > 1, true];
        var scope = new ComboBox();
        var choose = new Button { Content = T("选择图片", "Choose images"), Style = (Style)FindResource("ReviewAction"),
            Tag = "\uEB9F", Margin = new Thickness(10,0,0,0) };
        var row = new DockPanel();
        DockPanel.SetDock(choose, Dock.Right);
        row.Children.Add(choose);
        row.Children.Add(scope);
        void Scope(int index)
        {
            bool useSelection = custom[index];
            scope.ItemsSource = new[] { index == 0 ? T($"全部待标注 · {pendingImages.Length}", $"All pending · {pendingImages.Length}") :
                T($"全部已标注 · {labeledImages.Length}", $"All labeled · {labeledImages.Length}"),
                T($"自选图片 · {chosen[index].Length}", $"Selected · {chosen[index].Length}") };
            scope.SelectedIndex = useSelection ? 1 : 0;
            form.Children.Add(new Label { Content = T("图片范围", "Image scope"), Target = scope, FontWeight = FontWeights.SemiBold });
            form.Children.Add(row);
        }
        scope.SelectionChanged += (_, _) =>
        {
            if (scope.SelectedIndex >= 0) custom[modes.SelectedIndex == 0 ? 0 : 1] = scope.SelectedIndex == 1;
        };
        choose.Click += (_, _) =>
        {
            int index = modes.SelectedIndex == 0 ? 0 : 1;
            var picker = new ImageScopeDialog(p, chosen[index], index == 0) { Owner = dialog };
            if (picker.ShowDialog() != true) return;
            chosen[index] = picker.Selection;
            scope.ItemsSource = new[] { (string)scope.Items[0], T($"自选图片 · {chosen[index].Length}", $"Selected · {chosen[index].Length}") };
            scope.SelectedIndex = 1;
        };
        var runs = trainingRuns.Where(m => m.Task == p.Task).ToArray();
        var weights = new ComboBox { ItemsSource = runs, DisplayMemberPath = "DisplayName", SelectedIndex = 0 };
        string? local = null, video = null;
        var browse = new Button { Content = T("选择本地 .pt 文件", "Browse for .pt") };
        var pickVideo = new Button { Content = T("选择视频文件", "Select video") };
        browse.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "YOLO|*.pt" };
            if (picker.ShowDialog(dialog) == true) { local = picker.FileName; weights.SelectedIndex = -1; browse.Content = Path.GetFileName(local); }
        };
        weights.SelectionChanged += (_, _) => { if (weights.SelectedIndex >= 0) { local = null; browse.Content = T("选择本地 .pt 文件", "Browse for .pt"); } };
        pickVideo.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "Video|*.mp4;*.avi;*.mov;*.mkv;*.webm;*.m4v" };
            if (picker.ShowDialog(dialog) == true) { video = picker.FileName; pickVideo.Content = Path.GetFileName(video); }
        };
        var confidence = new Slider { Minimum = 0, Maximum = 1, Value = .4, TickFrequency = .01, IsSnapToTickEnabled = true, Style = (Style)FindResource("AugmentationSlider") };
        var confLabel = new TextBlock { Margin = new Thickness(0,12,0,4) };
        void ShowConfidence() => confLabel.Text = T("置信度", "Confidence") + $"  {confidence.Value:F2}";
        ShowConfidence();
        confidence.ValueChanged += (_, _) => ShowConfidence();
        var unit = new ComboBox { ItemsSource = new[] { T("按秒", "Seconds"), T("按帧", "Frames") }, SelectedIndex = 0 };
        var interval = new TextBox { Text = "1" };
        var limit = new TextBox { Text = "100" };
        var from = new ComboBox { ItemsSource = p.Categories.ToArray(), DisplayMemberPath = "Name", SelectedIndex = 0 };
        var to = new ComboBox { ItemsSource = p.Categories.ToArray(), DisplayMemberPath = "Name", SelectedIndex = 1 };
        string folder = Path.Combine(p.DirectoryPath, "backups");
        var backups = Directory.Exists(folder) ? Directory.GetFiles(folder, "labels-*.json").OrderDescending().ToArray() : [];
        var history = new ComboBox { ItemsSource = backups.Select(file => File.GetLastWriteTime(file).ToString("yyyy-MM-dd HH:mm:ss.fff")).ToArray(), SelectedIndex = 0 };
        void Field(string title, Control control)
        {
            form.Children.Add(new Label { Content = title, Target = control, FontWeight = FontWeights.SemiBold });
            form.Children.Add(control);
        }
        modes.SelectionChanged += (_, _) =>
        {
            form.Children.Clear();
            go.IsEnabled = true;
            switch (modes.SelectedIndex)
            {
                case 0:
                    Scope(0);
                    if (runs.Length > 0) Field(T("历史模型", "Trained model"), weights);
                    browse.Margin = new Thickness(0,8,0,0);
                    form.Children.Add(browse);
                    form.Children.Add(confLabel);
                    form.Children.Add(confidence);
                    hint.Text = T("跳过已标注图片和负样本。逐张确认后才保存，未审核候选仅在当前项目打开期间保留。",
                        "Skips labeled and negative images. Only approved suggestions are saved. Pending suggestions last until the project closes.");
                    go.Content = T("开始预标注", "Pre-label");
                    break;
                case 1:
                    form.Children.Add(pickVideo);
                    Field(T("抽帧方式", "Interval unit"), unit);
                    Field(T("间隔", "Interval"), interval);
                    Field(T("最多提取张数（1–1000）", "Frame limit (1–1000)"), limit);
                    hint.Text = T("从首帧开始，按秒使用视频平均帧率。重复图片自动跳过，保留原视频。", "Starts at frame zero. Seconds use average FPS. Duplicates are skipped and the video is kept.");
                    go.Content = T("抽帧并导入", "Extract and import");
                    break;
                case 2:
                    Scope(1);
                    Field(T("原类别", "From"), from);
                    Field(T("改为", "To"), to);
                    hint.Text = T("点击「选择图片」搜索或勾选，只修改匹配的标注。", "Choose images to search or check files. Only matching labels change.");
                    go.Content = T("修改类别", "Replace class");
                    go.IsEnabled = p.Categories.Count > 1;
                    break;
                default:
                    Field(T("保存前的项目快照", "Before-save snapshots"), history);
                    hint.Text = backups.Length == 0 ? T("暂无备份。", "No backups available.") : T("保留最近 10 份。仅恢复匹配图片的标注和负样本状态，保留其他图片和模型设置。",
                        "Keeps 10 snapshots. Restores labels and negative status for matching images only. Other images and model settings stay unchanged.");
                    go.Content = T("恢复标注", "Restore");
                    go.IsEnabled = backups.Length > 0;
                    break;
            }
            if (modes.SelectedIndex < 2 && environment == null)
            {
                hint.Text = T("请先在环境部署页检测或安装环境。", "Check or install the environment first.");
                go.IsEnabled = false;
            }
        };
        modes.SelectedIndex = 0;
        CancellationTokenSource? job = null;
        cancel.Click += (_, _) => dialog.Close();
        dialog.Closing += (_, e) => { if (job != null) { e.Cancel = true; job.Cancel(); } };
        bool Ask(string text) => MessageDialog.Confirm(dialog, T("确认操作", "Confirm"), text, T("继续", "Continue"));
        go.Click += async (_, _) =>
        {
            if (job != null || !annotation.PrepareTools()) return;
            using var stop = new CancellationTokenSource();
            job = stop;
            var ct = stop.Token;
            var progress = new Progress<string>(text => { if (job == stop) hint.Text = text; });
            go.IsEnabled = form.IsEnabled = modes.IsEnabled = false;
            cancel.Content = T("取消", "Cancel");
            bar.Visibility = Visibility.Visible;
            hint.Text = T("正在准备…", "Preparing…");
            string? success = null;
            try
            {
                var targets = scope.SelectedIndex == 0 ? p.Images.ToArray() : chosen[modes.SelectedIndex == 0 ? 0 : 1];
                switch (modes.SelectedIndex)
                {
                    case 0:
                        var model = local ?? (weights.SelectedItem as TrainingRun)?.WeightPath;
                        if (!File.Exists(model)) throw new InvalidOperationException(T("请选择有效模型。", "Choose a valid model."));
                        var pending = targets.Where(i => !i.IsNegative && i.Annotations.Count == 0).ToArray();
                        if (pending.Length == 0) throw new InvalidOperationException(T("范围内没有待标注图片。", "No pending images in scope."));
                        if (annotation.HasBatch && !Ask(T("新结果将替换未审核的候选。", "Replace pending suggestions?"))) break;
                        var results = await YoloRunner.BatchAsync(environment!, CurrentDevice, p, pending, model, confidence.Value, progress, ct);
                        ct.ThrowIfCancellationRequested();
                        if (results.Count == 0) throw new InvalidOperationException(T("未检测到目标，可降低置信度重试。", "No detections. Try lowering confidence."));
                        annotation.ReviewBatch(results);
                        success = T($"{results.Count} 张图片有候选，请逐张审核", $"Review suggestions on {results.Count} images");
                        break;
                    case 1:
                        if (video == null || !double.TryParse(interval.Text, out double step) || !double.IsFinite(step) || step <= 0 ||
                            (unit.SelectedIndex == 1 && step != Math.Truncate(step)) || !int.TryParse(limit.Text, out int max) || max is < 1 or > 1000)
                            throw new InvalidOperationException(T("请选择视频，间隔须为正数，帧间隔须为整数，张数为 1–1000。", "Select a video, use a positive interval (whole frames) and a limit of 1–1000."));
                        var imported = await YoloRunner.VideoAsync(environment!, p, video, step, unit.SelectedIndex == 0, max, progress, ct);
                        p.Images.AddRange(imported.Added);
                        annotation.RefreshAfterDatasetImport(imported.Added.FirstOrDefault(), []);
                        success = T($"导入 {imported.Added.Count} 张，跳过 {imported.SkippedCount} 张，失败 {imported.Errors.Count} 张",
                            $"Imported {imported.Added.Count}, skipped {imported.SkippedCount}, failed {imported.Errors.Count}");
                        break;
                    case 2:
                        if (from.SelectedItem is not LabelCategory src || to.SelectedItem is not LabelCategory dst || src.Id == dst.Id)
                            throw new InvalidOperationException(T("请选两个不同类别。", "Choose two different classes."));
                        int count = targets.Sum(i => i.Annotations.Count(a => a.ClassId == src.Id));
                        if (count == 0) throw new InvalidOperationException(T("范围内没有匹配标注。", "No matching annotations."));
                        if (Ask(T($"将 {count} 个标注从 {src.Name} 改成 {dst.Name}？", $"Change {count} labels from {src.Name} to {dst.Name}?")) &&
                            annotation.ChangeClass(targets, src.Id, dst.Id)) success = T("类别已更新", "Classes updated");
                        break;
                    default:
                        if (!Ask(T("覆盖匹配图片的标注和负样本状态？当前记录将自动备份。", "Replace matching labels and negative flags? Current records will be backed up."))) break;
                    {
                        await using var file = File.OpenRead(backups[history.SelectedIndex]);
                        var backup = await JsonSerializer.DeserializeAsync<AnnotationProject>(file, AnnotationProject.JsonOptions, ct);
                        file.Close();
                        if (backup != null && annotation.RestoreLabels(backup)) success = T("标注已恢复", "Annotations restored");
                        break;
                    }
                }
                hint.Text = T("未完成操作。", "No changes applied.");
            }
            catch (OperationCanceledException) { hint.Text = T("已取消", "Cancelled"); }
            catch (Exception ex) { hint.Text = ex.Message; }
            finally
            {
                job = null;
                bar.Visibility = Visibility.Collapsed;
                go.IsEnabled = form.IsEnabled = modes.IsEnabled = true;
                cancel.Content = T("关闭", "Close");
            }
            if (success != null) { dialog.Close(); ShowSuccess(success); }
        };
        dialog.ShowDialog();
    }
}
