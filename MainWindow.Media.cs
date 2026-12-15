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

    private async void Media_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartPrediction || environment is not { } installed || modelPath is not { } model) return;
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
        ReleaseImageSession();
        var device = PredictionDevice;
        var projectDirectory = (History.SelectedItem as TrainingRun)?.ProjectDirectory;
        await DoAsync(Activity.Predict, async ct =>
        {
            MediaProgress.Visibility = Visibility.Visible;
            MediaProgress.IsIndeterminate = true;
            PredictDetails.Text = T($"正在准备识别 · {DeviceName(device)}", $"Preparing prediction · {DeviceName(device)}");
            var unit = video ? T("帧", "frames") : T("张", "images");
            try
            {
                var result = await YoloRunner.PredictMediaAsync(installed, device, model, source, projectDirectory, Drawing(),
                    (done, total, _) => Dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested || MediaProgress.Visibility != Visibility.Visible) return;
                        MediaProgress.IsIndeterminate = total <= 0;
                        if (total > 0) MediaProgress.Value = Math.Min(1, (double)done / total);
                        PredictDetails.Text = $"{DeviceName(device)} · {done} / {(total > 0 ? total.ToString() : "—")} {unit}";
                    }), ct);
                using var input = File.OpenRead(result.Preview);
                PredictionImage.Source = ProjectImageFile.Decode(input);
                NoPrediction.Visibility = Visibility.Collapsed;
                resultPath = result.Preview;
                picturePath = null;
                PredictDetails.Text = T($"完成 {result.Processed} {unit} · 跳过 {result.Skipped} · 共 {result.Count} 个目标 · 在「识别结果」中打开目录",
                    $"Finished {result.Processed} {unit} · {result.Skipped} skipped · {result.Count} detections · Select Results to open the folder");
                if (operation == null) StatusLine.Text = T("识别完成。", "Prediction complete.");
                ShowSuccess(T("识别结果已保存", "Results saved"));
            }
            finally { MediaProgress.Visibility = Visibility.Collapsed; }
        });
    }
}
