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
        if (environment is not { } installed || IsBusy) return;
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
        ShowCurves(false);
        TrainProgress.IsIndeterminate = true;
        try
        {
            await DoAsync(Activity.ExportOnnx, async ct =>
            {
                await YoloRunner.ExportOnnxAsync(installed, weights.FileName, output.FileName, LogTrain, ct);
                TrainDetails.Text = T($"已保存 ONNX · {output.FileName}", $"ONNX saved · {output.FileName}");
                StatusLine.Text = T("ONNX 导出完成。", "ONNX export complete.");
                ShowSuccess(T("ONNX 导出成功", "ONNX model exported"));
            });
        }
        finally { TrainProgress.IsIndeterminate = false; }
    }

    private async void LivePredict_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartPrediction || environment is not { } installed || modelPath is not { } model) return;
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

    private async void StopPredict_Click(object sender, RoutedEventArgs e)
    {
        if (predictionOperation is { } running)
        {
            running.Cancel();
            return;
        }
        await ResumeLivePredictionAsync();
    }

    private async Task ResumeLivePredictionAsync()
    {
        if (!CanStartPrediction || environment is not { } installed || modelPath is not { } model ||
            lastLiveOptions is not { } options) return;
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

    private async void DeleteHistoryRun_Click(object sender, RoutedEventArgs e)
    {
        if (History.SelectedItem is TrainingRun run) await DeleteTrainingRunAsync(run);
    }

    private async Task DeleteTrainingRunAsync(TrainingRun run)
    {
        if (IsBusy || trainingReportOpen) return;
        string runDirectory;
        try { runDirectory = Path.GetFullPath(run.OutputDirectory); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowError(T("无法识别这次训练的文件夹路径。", "The training run folder path is invalid."));
            return;
        }

        if (!MessageDialog.Confirm(this, T("删除训练模型", "Delete trained model"),
                T($"确定永久删除此模型及这次训练生成的文件吗？\n\n{run.DisplayName}\n{runDirectory}\n\n包括权重、训练报告、日志和该次训练的数据集副本。项目中的原始图片和标注不受影响。",
                    $"Permanently delete this model and files from the training run?\n\n{run.DisplayName}\n{runDirectory}\n\nThis removes the weights, report, log, and dataset copy from this run. The project's source images and annotations are kept."),
                T("永久删除", "Delete permanently"))) return;

        bool deletingSelectedModel = string.Equals(modelPath, run.WeightPath, StringComparison.OrdinalIgnoreCase);
        await DoAsync(Activity.DeleteTrainingRun, async _ =>
        {
            string? cleanupWarning = await Task.Run(() => YoloRunner.DeleteTrainingRun(settings.Root, projects, run));
            if (deletingSelectedModel)
            {
                modelPath = null;
                lastLiveOptions = null;
                ResetPreview();
                ModelPathHint.Text = T("从训练历史选择一个模型，或指定本地 .pt 文件。", "Choose a model from training history or browse for a local .pt file.");
                ModelPathHint.ToolTip = null;
                if (picturePath is { } image)
                {
                    try { PreviewPicture(image); }
                    catch (Exception error) { picturePath = null; PredictDetails.Text = error.Message; }
                }
                else
                {
                    PredictionImage.Source = null;
                    NoPrediction.Visibility = Visibility.Visible;
                    PredictDetails.Text = "";
                }
            }
            RefreshHistory(selectNewestIfMissing: false);
            StatusLine.Text = cleanupWarning ?? T($"已删除训练模型“{run.DisplayName}”。", $"Deleted trained model “{run.DisplayName}”.");
            if (cleanupWarning is not null) ShowError(cleanupWarning);
        });
    }

    private async Task RunLivePredictionAsync(EnvironmentStatus installed, string model, LiveOptions options)
    {
        if (!CanStartPrediction) return;
        using var mouseActivity = options.AvoidMouseConflicts && options.Action is (LiveAction.LeftClick or LiveAction.RightClick)
            ? new LiveMouseActivity() : null;
        if (mouseActivity is { IsMonitoring: false })
        {
            ShowError(T("无法检测鼠标活动。请重试，或取消勾选「避免鼠标冲突」后再开始。",
                "Could not monitor mouse activity. Try again or clear Avoid mouse conflicts before starting."));
            return;
        }

        bool stopRegistered = hotkey?.TryRegisterLiveStop(() => predictionOperation?.Cancel()) == true;
        if (!stopRegistered && options.Action != LiveAction.None)
        {
            ShowError(T("Ctrl+Alt+F12 已被占用。释放该快捷键后再启用动作，或选择「仅预览」。",
                "Ctrl+Alt+F12 is already in use. Free the shortcut to enable actions, or select Preview only."));
            return;
        }

        lastLiveOptions = options;
        var previousImage = PredictionImage.Source;
        var previousPlaceholder = NoPrediction.Visibility;
        string device = PredictionDevice;
        string? lastStatus = null;
        bool fired = false;
        long? lastSeen = null;
        long? lastAction = null;
        long actionsSent = 0;
        var stats = new FrameStats();
        try
        {
            await DoAsync(Activity.LivePredict, async ct =>
            {
                await YoloRunner.RunLiveAsync(installed, device, model, options.Window, options.Region, options.Confidence, options.TriggerClass, status =>
                {
                    _ = Dispatcher.InvokeAsync(() =>
                    {
                        if (predictionOperation?.Token != ct || ct.IsCancellationRequested) return;
                        lastStatus = status;
                        PredictDetails.Text = status;
                    });
                }, frame => Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    PredictionImage.Source = frame.Image;
                    ResultActions.IsEnabled = SavePrediction.IsEnabled = true;
                    NoPrediction.Visibility = Visibility.Collapsed;
                    bool background = !options.Window.IsForeground;
                    bool blocked = false;
                    bool mouseBusy = false;
                    if (!background && options.Action != LiveAction.None)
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
                                mouseBusy = mouseActivity?.IsBusy == true;
                                if (!mouseBusy && options.Window.TrySend(options.Action, options.KeyBinding, match.X, match.Y))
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
                        $"Live · {DeviceName(device)} · {frame.Hits.Length} detections · {actionsSent} actions") + stats.Format(frame);
                    if (background && options.Action != LiveAction.None)
                        PredictDetails.Text += T(" · 目标在后台，动作已暂停", " · Target in background, actions paused");
                    else if (mouseBusy) PredictDetails.Text += T(" · 鼠标使用中，已跳过点击", " · Mouse in use, click skipped");
                    else if (blocked) PredictDetails.Text += T(" · 动作已跳过", " · Action skipped");
                    PredictDetails.Text += stopRegistered
                        ? T(" · Ctrl+Alt+F12 停止", " · Ctrl+Alt+F12 to stop")
                        : T(" · 返回 YoloHelper 点击「停止」", " · Return to YoloHelper and select Stop");
                }).Task, ct, Drawing());
                if (lastStatus is not null) PredictDetails.Text = lastStatus;
            });
        }
        finally
        {
            hotkey?.UnregisterLiveStop();
            if (picturePath is not null || currentResult is not null)
            {
                PredictionImage.Source = previousImage;
                NoPrediction.Visibility = previousPlaceholder;
            }
        }
    }
}
