using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class ModelComparisonDialog : DialogWindow
{
    private readonly ComboBox a = new(), b = new();
    private readonly StackPanel body = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button test = new() { Content = T("选择图片对比", "Compare on image") };
    private readonly Button cancel = new() { Content = T("取消", "Cancel"), Visibility = Visibility.Collapsed };
    private readonly EnvironmentStatus? environment;
    private readonly string device;
    private CancellationTokenSource? work;
    private bool closing;

    internal ModelComparisonDialog(TrainingRun[] models, TrainingRun? selected, EnvironmentStatus? environment, string device)
    {
        this.environment = environment;
        this.device = device;
        Title = T("模型对比", "Compare models");
        Width = Math.Min(1000, SystemParameters.WorkArea.Width);
        Height = 740;
        var root = new DockPanel { Margin = new Thickness(18) };
        Content = root;
        var selectors = new UniformGrid { Columns = 2 };
        DockPanel.SetDock(selectors, Dock.Top);
        root.Children.Add(selectors);
        foreach (var box in new[] { a, b })
        {
            box.DisplayMemberPath = nameof(TrainingRun.DisplayName);
            box.ItemsSource = models;
            var row = new DockPanel { Margin = new Thickness(4) };
            row.Children.Add(new Label { Content = box == a ? "A" : "B", FontWeight = FontWeights.Bold, Target = box });
            row.Children.Add(box);
            selectors.Children.Add(row);
        }
        a.SelectedItem = selected ?? models[0];
        b.SelectedItem = models.First(x => !ReferenceEquals(x, a.SelectedItem));
        var bar = new DockPanel { Margin = new Thickness(4, 8, 4, 12) };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        test.Style = (Style)FindResource("PrimaryButton");
        foreach (var button in new[] { test, cancel })
        {
            DockPanel.SetDock(button, Dock.Right);
            bar.Children.Add(button);
        }
        bar.Children.Add(status);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        a.SelectionChanged += (_, _) => Refresh();
        b.SelectionChanged += (_, _) => Refresh();
        Loaded += (_, _) => Refresh();
        test.Click += async (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "Image|*.jpg;*.jpeg;*.png;*.bmp" };
            if (picker.ShowDialog(this) == true) await CompareAsync(picker.FileName);
        };
        cancel.Click += (_, _) => work?.Cancel();
        Closing += (_, e) =>
        {
            if (work == null) return;
            e.Cancel = closing = true;
            work.Cancel();
        };
    }

    private TrainingRun[] Pair => [(TrainingRun)a.SelectedItem, (TrainingRun)b.SelectedItem];

    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (work != null) return;
        work = new();
        a.IsEnabled = b.IsEnabled = false;
        test.Visibility = Visibility.Collapsed;
        cancel.Visibility = Visibility.Visible;
        try { await action(work.Token); }
        catch (OperationCanceledException) { status.Text = T("已取消", "Cancelled"); }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            work.Dispose();
            work = null;
            a.IsEnabled = b.IsEnabled = true;
            cancel.Visibility = Visibility.Collapsed;
            test.Visibility = Visibility.Visible;
            if (closing) Close();
        }
    }

    internal static string? Validation(TrainingRun run, CancellationToken ct)
    {
        try
        {
            var root = Path.Combine(run.OutputDirectory, "dataset");
            var labels = Path.Combine(root, "labels", "val");
            var images = Path.Combine(root, "images", "val");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Append(string path)
            {
                ct.ThrowIfCancellationRequested();
                using var file = File.OpenRead(path);
                hash.AppendData(SHA256.HashData(file));
            }
            Append(Path.Combine(root, "data.yaml"));
            var files = Directory.GetFiles(images, "*.png");
            if (files.Length == 0 || files.Length != Directory.GetFiles(labels, "*.txt").Length) return null;
            foreach (var path in files.Order(StringComparer.Ordinal))
            {
                Append(path);
                Append(Path.Combine(labels, Path.GetFileNameWithoutExtension(path) + ".txt"));
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private async void Refresh()
    {
        if (work != null || a.SelectedItem == null || b.SelectedItem == null) return;
        body.Children.Clear();
        test.IsEnabled = false;
        var pair = Pair;
        if (pair[0] == pair[1] || pair[0].Task != pair[1].Task)
        {
            status.Text = T("请选择两个不同的同任务模型。", "Select two different models for the same task.");
            return;
        }
        await Run(async ct =>
        {
            status.Text = T("正在核对验证集…", "Checking validation data…");
            var data = await Task.Run(() => pair.Select(run => (Metrics: TrainingMetrics.Load(run),
                Hash: Validation(run, ct), Size: new FileInfo(run.WeightPath).Length)).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            string validation = data.Any(d => d.Hash == null) ? T("验证集不完整，无法确认指标可比性。", "Validation data incomplete. Scores may not be comparable.") :
                data[0].Hash == data[1].Hash ? T("验证集一致", "Matching validation sets") :
                T("验证集不同，请勿直接按分数排名。", "Validation sets differ. Avoid ranking by scores alone.");
            body.Children.Add(new TextBlock { Text = validation, Foreground = (System.Windows.Media.Brush)FindResource(
                data[0].Hash != null && data[0].Hash == data[1].Hash ? "Accent" : "Warning"), Margin = new Thickness(6) });
            var grid = new UniformGrid { Columns = 3 };
            void Row(string label, Func<int, string?> read)
            {
                foreach (var value in new[] { label, read(0), read(1) })
                    grid.Children.Add(new TextBlock { Text = value ?? "—", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 4) });
            }
            Row(T("训练参数", "Training parameters"), i => (i == 0 ? "A  " : "B  ") + pair[i].Architecture);
            Row(T("权重大小", "Weights"), i => $"{data[i].Size / 1048576d:F2} MiB");
            Row(T("完成轮数", "Epochs completed"), i => (pair[i].CompletedEpochs ?? data[i].Metrics?.LastEpoch)?.ToString());
            Row(T("图片尺寸", "Image size"), i => data[i].Metrics?.Parameters.ImageSize?.ToString());
            Row(T("批量大小", "Batch"), i => data[i].Metrics?.Parameters.Batch?.ToString());
            Row(T("训练设备", "Training device"), i => pair[i].Device);
            var series = data.Select(d => d.Metrics?.Series ?? []).ToArray();
            foreach (var key in series.SelectMany(s => s).Select(s => s.Name).Distinct().Where(k => k.StartsWith("metrics/")))
                Row(T("末轮 ", "Final ") + key[8..], i =>
                {
                    var line = series[i].FirstOrDefault(s => s.Name == key);
                    return line != null && line.Points[^1].Epoch == data[i].Metrics?.LastEpoch ? line.Points[^1].Value.ToString("P2") : null;
                });
            body.Children.Add(new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(10), Child = grid });
            var common = series[0].Select(s => s.Name).Intersect(series[1].Select(s => s.Name)).OrderByDescending(k => k.Contains("mAP50-95")).ToArray();
            if (common.Length > 0)
            {
                var chart = new ContentControl();
                var choice = new ComboBox { ItemsSource = common, Margin = new Thickness(0, 10, 0, 8) };
                choice.SelectionChanged += (_, _) =>
                {
                    if (choice.SelectedItem is string name)
                        chart.Content = TrainingReportDialog.ComparisonChart(name, pair[0].Task,
                            series[0].First(s => s.Name == name), series[1].First(s => s.Name == name));
                };
                body.Children.Add(choice);
                body.Children.Add(chart);
                choice.SelectedIndex = 0;
            }
            else body.Children.Add(new TextBlock { Text = T("缺少共同曲线，请检查 results.csv。", "No shared curves. Check results.csv.") });
            test.IsEnabled = environment != null;
            status.Text = environment == null ? T("检测环境后可进行图片对比。", "Check the environment to compare predictions.") :
                device + T(" · 尺寸 640 · 置信度 0.25 · 预热后取 5 次推理中位数", " · 640 px · confidence 0.25 · median of 5 after warm-up");
        });
    }

    internal Task CompareAsync(string path) => Run(async ct =>
    {
        if (environment == null) return;
        var pair = Pair;
        if (body.Children.OfType<UniformGrid>().FirstOrDefault() is { } old) body.Children.Remove(old);
        using var sourceLock = File.OpenRead(path);
        var images = new UniformGrid { Columns = 2 };
        body.Children.Insert(0, images);
        for (int i = 0; i < 2; i++)
        {
            string name = i == 0 ? "A" : "B";
            status.Text = T($"正在测试 {name} · {i + 1}/2 · {device}", $"Testing {name} · {i + 1}/2 · {device}");
            var result = await YoloRunner.PredictAsync(environment, device, pair[i].WeightPath, path, _ => { }, ct,
                benchmark: true);
            var bitmap = await Task.Run(() =>
            {
                using var file = new MemoryStream(result.Image);
                return ProjectImageFile.Decode(file);
            }, ct);
            var save = new Button { Content = T($"保存 {name} 结果图", $"Save {name} image") };
            save.Click += (_, _) =>
            {
                var picker = new SaveFileDialog { FileName = $"prediction-{name}.png", Filter = "PNG (*.png)|*.png" };
                if (picker.ShowDialog(this) != true) return;
                try { ProjectImageFile.WritePng(bitmap, picker.FileName); }
                catch (Exception error) { MessageDialog.ShowNotice(this, T("保存失败", "Save failed"), error.Message, true); }
            };
            images.Children.Add(new StackPanel { Margin = new Thickness(5), Children = {
                new TextBlock { Text = name + T($" · {result.Count} 个目标", $" · {result.Count} objects") + $" · {result.Milliseconds:F2} ms", FontWeight = FontWeights.SemiBold },
                new Image { Source = bitmap, Height = 265, ToolTip = path }, save } });
        }
        status.Text = $"{Path.GetFileName(path)} · {device} · 640 · conf 0.25 · " + T("纯推理耗时中位数（5 次）", "Median inference only (5 runs)");
    });
}
