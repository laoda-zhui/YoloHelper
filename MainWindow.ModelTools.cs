using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private LiveOptions? lastLiveOptions;

    private async void ExportOnnx_Click(object sender, RoutedEventArgs e)
    {
        if (environment is not { } installed || operation is not null) return;
        var recent = RecentRun(project);
        var weights = new OpenFileDialog
        {
            Title = T("选择要导出的 PyTorch 权重", "Choose PyTorch weights to export"),
            Filter = T("Ultralytics 权重 (*.pt)|*.pt", "Ultralytics weights (*.pt)|*.pt"),
            FileName = recent?.WeightPath ?? ""
        };
        if (weights.ShowDialog(this) != true) return;
        var output = new SaveFileDialog
        {
            Title = T("保存 ONNX 模型", "Save ONNX model"),
            Filter = T("ONNX 模型 (*.onnx)|*.onnx", "ONNX model (*.onnx)|*.onnx"),
            DefaultExt = ".onnx",
            FileName = Path.GetFileNameWithoutExtension(weights.FileName) + ".onnx"
        };
        if (output.ShowDialog(this) != true) return;
        TrainDetails.Text = T("正在导出 ONNX（640 × 640）…", "Exporting ONNX (640 × 640)…");
        TrainProgress.IsIndeterminate = true;
        try
        {
            await DoAsync(Activity.ExportOnnx, async ct =>
            {
                await YoloRunner.ExportOnnxAsync(installed, weights.FileName, output.FileName, LogTrain, ct);
                TrainDetails.Text = T($"已保存 ONNX · {output.FileName}", $"ONNX saved · {output.FileName}");
                StatusLine.Text = T("ONNX 导出完成。", "ONNX export complete.");
            });
        }
        finally { TrainProgress.IsIndeterminate = false; }
    }

    private async void LivePredict_Click(object sender, RoutedEventArgs e)
    {
        if (environment is not { } installed || modelPath is not { } model || operation is not null) return;
        if (!File.Exists(model))
        {
            ShowError(T("模型文件已移动，请重新选择。", "The model file has moved. Select it again."));
            return;
        }
        var dialog = new LivePredictionDialog(model, ct => YoloRunner.ReadModelClassesAsync(installed, model, ct),
            settings.Screenshot, settings.FullScreenScreenshot) { Owner = this };
        capturing = true;
        bool started;
        try { started = dialog.ShowDialog() == true; }
        finally
        {
            capturing = false;
            ScheduleUpdatePrompt();
        }
        if (!started || dialog.Options is not { } options) return;
        await RunLivePredictionAsync(installed, model, options);
    }

    private async void ResumeLivePredict_Click(object sender, RoutedEventArgs e)
    {
        if (environment is not { } installed || modelPath is not { } model || lastLiveOptions is not { } options ||
            operation is not null) return;
        if (!options.Window.IsAvailable || !File.Exists(model))
        {
            lastLiveOptions = null;
            RefreshControls();
            ShowError(T("上次使用的目标窗口或模型已不可用。请重新设置窗口实时识别。",
                "The previous window or model is unavailable. Configure live window prediction again."));
            return;
        }
        await RunLivePredictionAsync(installed, model, options);
    }

    private async Task RunLivePredictionAsync(EnvironmentStatus installed, string model, LiveOptions options)
    {
        bool stopRegistered = hotkey?.TryRegisterLiveStop(() => operation?.Cancel()) == true;
        if (!stopRegistered && options.Action != LiveAction.None)
        {
            ShowError(T("Ctrl+Alt+F12 已被占用。释放该快捷键后再启用动作，或选择「仅预览」。",
                "Ctrl+Alt+F12 is already in use. Free the shortcut to enable actions, or select Preview only."));
            return;
        }

        lastLiveOptions = options;
        var previousImage = PredictionImage.Source;
        var previousPlaceholder = NoPrediction.Visibility;
        string device = CurrentDevice;
        string? lastStatus = null;
        bool fired = false;
        long? lastSeen = null;
        long? lastAction = null;
        long actionsSent = 0;
        try
        {
            await DoAsync(Activity.LivePredict, async ct =>
            {
                await YoloRunner.RunLiveAsync(installed, device, model, options.Window, options.Region, options.Confidence, options.TriggerClass, status =>
                {
                    _ = Dispatcher.InvokeAsync(() =>
                    {
                        if (activity != Activity.LivePredict || ct.IsCancellationRequested) return;
                        lastStatus = status;
                        PredictDetails.Text = status;
                    });
                }, frame => Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    PredictionImage.Source = frame.Image;
                    NoPrediction.Visibility = Visibility.Collapsed;
                    bool blocked = false;
                    if (options.Action != LiveAction.None)
                    {
                        var match = frame.FindTriggerHit(options.TriggerClass);
                        var now = Environment.TickCount64;
                        if (match is null)
                        {
                            if (lastSeen is { } seen && now - seen >= 500) fired = false;
                        }
                        else
                        {
                            lastSeen = now;
                            bool due = options.RepeatMilliseconds is { } ms
                                ? lastAction is not { } previous || now - previous >= ms
                                : !fired;
                            if (due && now - frame.CapturedAt <= 1200)
                            {
                                if (options.Window.TrySend(options.Action, options.KeyBinding, match.X, match.Y))
                                {
                                    fired = true;
                                    lastAction = now;
                                    actionsSent++;
                                }
                                else blocked = true;
                            }
                        }
                    }
                    PredictDetails.Text = T(
                        $"实时 · {DeviceName(device)} · {frame.Hits.Length} 个目标 · 动作 {actionsSent} 次",
                        $"Live · {DeviceName(device)} · {frame.Hits.Length} detections · {actionsSent} actions");
                    if (blocked) PredictDetails.Text += T(" · 动作已跳过", " · Action skipped");
                    StatusLine.Text = stopRegistered
                        ? T("Ctrl+Alt+F12 停止实时识别。", "Press Ctrl+Alt+F12 to stop live prediction.")
                        : T("返回 YoloHelper，点击「停止」。", "Return to YoloHelper and select Stop.");
                }).Task, ct);
                if (lastStatus is not null) PredictDetails.Text = lastStatus;
                StatusLine.Text = "";
            });
        }
        finally
        {
            hotkey?.UnregisterLiveStop();
            if (picturePath is not null || resultPath is not null)
            {
                PredictionImage.Source = previousImage;
                NoPrediction.Visibility = previousPlaceholder;
            }
        }
    }
}
