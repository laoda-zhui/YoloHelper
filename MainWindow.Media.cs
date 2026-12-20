using System.Windows;
using Microsoft.Win32;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private sealed class FrameStats
    {
        private readonly Queue<long> times = new();
        public string Format(LiveFrame frame)
        {
            long now = Environment.TickCount64;
            while (times.TryPeek(out var start) && now - start > 2000) times.Dequeue();
            times.Enqueue(now);
            var fps = times.Count > 1 ? $"{1000d * (times.Count - 1) / Math.Max(1, now - times.Peek()):F1}" : "—";
            return $" · {fps} FPS · {frame.Milliseconds:F1} ms";
        }
    }

    private void InitializePredictionOptions()
    {
        BoxColor.ItemsSource = new[] { T("按类别", "By class"), T("天蓝", "Blue"), T("绿色", "Green"),
            T("黄色", "Yellow"), T("红色", "Red"), T("白色", "White") };
        BoxWidth.ItemsSource = new object[] { T("自动", "Auto"), 1, 2, 3, 4, 5, 6, 8 };
        BoxFont.ItemsSource = new object[] { T("自动", "Auto"), 12, 14, 16, 18, 20, 24, 28, 32, 40 };
        BoxColor.SelectedIndex = BoxWidth.SelectedIndex = BoxFont.SelectedIndex = 0;
        CameraResolution.ItemsSource = new[] { 480, 640, 960, 1280 };
        CameraResolution.SelectedItem = 1280;
        CameraFps.ItemsSource = new[] { 5, 10, 15, 20, 25, 30 };
        CameraFps.SelectedItem = 15;
    }

    private DrawingOptions Drawing() => new(
        new string?[] { null, "#38BDF8", "#4ADE80", "#FDE047", "#FF6961", "#FFFFFF" }[BoxColor.SelectedIndex],
        BoxWidth.SelectedItem as int? ?? 0, BoxFont.SelectedItem as int? ?? 0, Math.Round(MediaConfidence.Value, 2));

    private void Results_Click(object sender, RoutedEventArgs e)
    {
        if (resultPath == null) return;
        var folder = Path.GetDirectoryName(resultPath);
        if (Directory.Exists(folder)) OpenInWindows(folder);
        else ShowError(T("结果目录已移动或删除。", "The results folder was moved or deleted."));
    }

    private sealed record MediaPreview(string Source, bool Video, DrawingOptions Drawing);
    private MediaPreview? mediaPreview;

    private string? PickOutputFolder()
    {
        var picker = new OpenFolderDialog { Title = T("选择保存位置（新建结果子目录）", "Choose destination for a new results folder") };
        return picker.ShowDialog(this) == true ? picker.FolderName : null;
    }

    private async void ExportResults_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartPrediction || currentResult is not { } result) return;
        if (mediaPreview is { } media)
        {
            if (!MessageDialog.Confirm(this, T("保存完整结果", "Save full results"),
                T("预览仅保留最后一帧。将使用原参数重新识别当前源文件或文件夹并保存，请确保内容未变。",
                  "Only the last preview was retained. This will rerun the original settings on the current source. Check that it has not changed."),
                T("继续", "Continue"))) return;
            if (PickOutputFolder() is { } target) await RunMediaAsync(media, target);
            return;
        }
        if (PickOutputFolder() is not { } folder) return;
        var output = Path.Combine(folder, $"predict-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, "prediction.png"), result.Image);
            if (result.Reports != null)
                foreach (var (name, bytes) in result.Reports) File.WriteAllBytes(Path.Combine(output, name), bytes);
            resultPath = Path.Combine(output, "prediction.png");
            ResultsButton.IsEnabled = true;
            ShowSuccess(T("结果图和报告已保存", "Image and reports saved"));
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private async void Media_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartPrediction || environment == null || modelPath == null || !CheckPredictionModel(modelPath)) return;
        bool video = sender == VideoButton;
        string source;
        if (video)
        {
            var picker = new OpenFileDialog { Title = T("选择视频并识别", "Choose video to predict"),
                Filter = "Video (*.mp4;*.avi;*.mov;*.mkv;*.webm)|*.mp4;*.avi;*.mov;*.mkv;*.webm" };
            if (picker.ShowDialog(this) != true) return;
            source = picker.FileName;
        }
        else
        {
            var picker = new OpenFolderDialog { Title = T("识别文件夹中的图片（不含子目录）", "Predict images in folder (excluding subfolders)") };
            if (picker.ShowDialog(this) != true) return;
            source = picker.FolderName;
        }
        bool save = SaveMedia.IsChecked == true;
        SaveMedia.IsChecked = false;
        string? folder = save ? PickOutputFolder() : null;
        if (save && folder == null) return;
        await RunMediaAsync(new(source, video, Drawing()), folder);
    }

    private async Task RunMediaAsync(MediaPreview request, string? folder)
    {
        if (!CanStartPrediction || environment is not { } installed || modelPath is not { } model) return;
        if (!CheckPredictionModel(model)) return;
        var (source, video, drawing) = request;
        ReleaseImageSession();
        var device = PredictionDevice;
        await DoAsync(Activity.Predict, async ct =>
        {
            MediaProgress.Visibility = Visibility.Visible;
            MediaProgress.IsIndeterminate = true;
            PredictDetails.Text = T($"正在准备识别 · {DeviceName(device)}", $"Preparing prediction · {DeviceName(device)}");
            var unit = video ? T("帧", "frames") : T("张", "images");
            try
            {
                var result = await YoloRunner.PredictMediaAsync(installed, device, model, source, folder, drawing,
                    (done, total, _) => Dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested || MediaProgress.Visibility != Visibility.Visible) return;
                        MediaProgress.IsIndeterminate = total <= 0;
                        if (total > 0) MediaProgress.Value = Math.Min(1, (double)done / total);
                        PredictDetails.Text = $"{DeviceName(device)} · {done} / {(total > 0 ? total.ToString() : "—")} {unit}";
                    }), ct);
                using var input = new MemoryStream(result.Preview);
                PredictionImage.Source = ProjectImageFile.Decode(input);
                NoPrediction.Visibility = Visibility.Collapsed;
                resultPath = result.SavedPath == null ? null : Path.Combine(result.SavedPath, "preview.png");
                currentResult = new Prediction(result.Preview, "media", result.Count);
                mediaPreview = request;
                picturePath = null;
                PredictDetails.Text = T($"完成 {result.Processed} {unit} · 跳过 {result.Skipped} · 共 {result.Count} 个目标",
                    $"Finished {result.Processed} {unit} · {result.Skipped} skipped · {result.Count} detections") +
                    (folder == null ? T(" · 仅预览，保存完整结果需重新识别", " · Preview only. Saving all requires a rerun.") :
                        T(" · 已保存", " · Saved"));
                if (operation == null) StatusLine.Text = T("识别完成。", "Prediction complete.");
                if (folder != null) ShowSuccess(T("识别结果已保存", "Results saved"));
            }
            finally { MediaProgress.Visibility = Visibility.Collapsed; }
        });
    }
}
