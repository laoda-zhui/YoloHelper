using System.Globalization;
using System.Windows;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private CameraFeed? cameraFeed;
    private CancellationTokenSource? cameraRefresh;
    private string? previousCameraId;
    private bool cameraHasStarted;
    private bool cameraSelectionChanging;
    private bool cameraFailed;

    private async void CameraPredict_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartPrediction || modelPath is null || environment is null) return;
        ReleaseImageSession();
        CameraPanel.Visibility = CameraPreview.Visibility = Visibility.Visible;
        SaveMedia.Visibility = ImagePredictionActions.Visibility = ImagePredictionPreview.Visibility = PredictDetails.Visibility = Visibility.Collapsed;
        CameraPrivacyButton.Visibility = Visibility.Collapsed;
        await RefreshCamerasAsync();
        if (CameraPanel.Visibility == Visibility.Visible)
        {
            if (CameraDevices.IsEnabled) CameraDevices.Focus();
            else RefreshCamerasButton.Focus();
        }
    }

    private void CloseCamera_Click(object sender, RoutedEventArgs e)
    {
        CloseCameraPanel();
        MediaActions.Focus();
    }

    private void CloseCameraPanel()
    {
        if (CameraPanel.Visibility != Visibility.Visible) return;
        if (predictionActivity == Activity.CameraPredict) predictionOperation?.Cancel();
        cameraRefresh?.Cancel();
        CameraPanel.Visibility = CameraPreview.Visibility = Visibility.Collapsed;
        SaveMedia.Visibility = ImagePredictionActions.Visibility = ImagePredictionPreview.Visibility = PredictDetails.Visibility = Visibility.Visible;
        ClearCameraPreview();
        RefreshCameraControls();
    }

    private async void RefreshCameras_Click(object sender, RoutedEventArgs e) => await RefreshCamerasAsync();

    private async Task RefreshCamerasAsync()
    {
        cameraRefresh?.Cancel();
        using var cancellation = new CancellationTokenSource();
        cameraRefresh = cancellation;
        if (cameraFeed is null) CameraStatus.Text = T("正在查找摄像头…", "Looking for cameras…");
        RefreshCameraControls();
        try
        {
            var cameras = await CameraCapture.ListAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var old = CameraDevices.SelectedItem as CameraDevice;
            var preferred = old?.Id ?? (cameraFeed is null ? previousCameraId : null);
            var selected = cameras.FirstOrDefault(camera => string.Equals(camera.Id, preferred, StringComparison.OrdinalIgnoreCase))
                ?? (preferred is null && cameraFeed is null ? cameras.FirstOrDefault() : null);

            cameraSelectionChanging = true;
            try
            {
                CameraDevices.ItemsSource = cameras;
                CameraDevices.SelectedItem = selected;
            }
            finally { cameraSelectionChanging = false; }

            if (cameraFeed is { } feed && old is not null && selected is null)
            {
                feed.Select(null);
                ShowCameraError(new CameraCaptureException(T("原摄像头已断开。请选择其他设备，或重新插入后刷新。",
                    "The previous camera was disconnected. Select another device or reconnect it and refresh.")));
            }
            else if (cameraFeed is null)
            {
                cameraFailed = false;
                CameraStatus.Text = cameras.Count == 0
                    ? T("未找到可用的摄像头。连接或启用设备后点击「刷新」。",
                        "No cameras are available. Connect or enable a camera, then select Refresh.")
                    : selected is null
                        ? T("请选择摄像头。", "Choose a camera.")
                        : T("准备就绪。点击按钮打开摄像头。", "Ready. Start prediction to open the camera.");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (CameraCaptureException error)
        {
            if (!cancellation.IsCancellationRequested)
            {
                if (cameraFeed is null) ShowCameraError(error);
                else ShowError(error.Message, T("刷新摄像头", "Refresh cameras"));
            }
        }
        finally
        {
            if (cameraRefresh == cancellation)
            {
                cameraRefresh = null;
                RefreshCameraControls();
            }
        }
    }

    private void CameraDevices_Changed(object sender, RoutedEventArgs e)
    {
        if (cameraSelectionChanging || CameraDevices.SelectedItem is not CameraDevice camera) return;
        previousCameraId = camera.Id;
        if (cameraFeed is { } feed && predictionOperation?.IsCancellationRequested == false)
        {
            cameraFailed = false;
            ClearCameraPreview();
            feed.Select(camera);
        }
        else if (cameraFeed is null)
        {
            cameraFailed = false;
            CameraPrivacyButton.Visibility = Visibility.Collapsed;
            CameraStatus.Text = T("准备就绪。点击按钮打开摄像头。", "Ready. Start prediction to open the camera.");
        }
        RefreshCameraControls();
    }

    private void RetryCamera_Click(object sender, RoutedEventArgs e)
    {
        if (cameraFeed is not { } feed || CameraDevices.SelectedItem is not CameraDevice camera) return;
        cameraFailed = false;
        feed.Select(camera);
        RefreshCameraControls();
    }

    private void CameraPrivacy_Click(object sender, RoutedEventArgs e) => OpenInWindows("ms-settings:privacy-webcam");

    private async void CameraAction_Click(object sender, RoutedEventArgs e)
    {
        if (predictionActivity == Activity.CameraPredict)
        {
            predictionOperation?.Cancel();
            RefreshCameraControls();
            return;
        }
        if (!CanStartPrediction || environment is not { } installed || modelPath is not { } model ||
            CameraDevices.SelectedItem is not CameraDevice camera) return;
        if (!File.Exists(model))
        {
            ShowError(T("模型文件已移动，请重新选择。", "The model file has moved. Select it again."));
            return;
        }
        if ((!double.TryParse(CameraConfidence.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var confidence) &&
             !double.TryParse(CameraConfidence.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out confidence)) ||
            !double.IsFinite(confidence) || confidence is < 0 or > 1)
        {
            CameraStatus.Text = T("请输入 0 到 1 之间的置信度。", "Enter a confidence threshold from 0 to 1.");
            CameraConfidence.Focus();
            return;
        }

        var device = PredictionDevice;
        previousCameraId = camera.Id;
        cameraHasStarted = true;
        cameraFailed = false;
        ClearCameraPreview();
        var stats = new FrameStats();
        var feed = new CameraFeed(async (selected, token) => await CameraCapture.OpenAsync(selected, token),
            selected =>
            {
                ClearCameraPreview();
                CameraPrivacyButton.Visibility = Visibility.Collapsed;
                CameraStatus.Text = T($"正在打开 {selected.DisplayName}…", $"Opening {selected.DisplayName}…");
            }, ShowCameraError, (int)CameraFps.SelectedItem);
        feed.Select(camera);
        cameraFeed = feed;
        try
        {
            await DoAsync(Activity.CameraPredict, async ct =>
            {
                using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var token = session.Token;
                CameraStatus.Text = T($"正在用 {DeviceName(device)} 加载模型…", $"Loading model on {DeviceName(device)}…");
                var capture = feed.RunAsync(token);
                var inference = YoloRunner.RunCameraAsync(installed, device, model, confidence,
                    frameCancellation => Dispatcher.InvokeAsync(() => feed.ReadAsync(frameCancellation), cancellationToken: frameCancellation,
                        priority: System.Windows.Threading.DispatcherPriority.Normal).Task.Unwrap(),
                    _ => { },
                    (frame, generation) => Dispatcher.InvokeAsync(() =>
                    {
                        if (token.IsCancellationRequested || feed.Generation != generation) return;
                        CameraImage.Source = frame.Image;
                        CameraSnapshot.IsEnabled = true;
                        NoCameraFrame.Visibility = Visibility.Collapsed;
                        CameraStatus.Text = T($"实时 · {DeviceName(device)} · {frame.Hits.Length} 个目标",
                            $"Live · {DeviceName(device)} · {frame.Hits.Length} detections") + stats.Format(frame);
                    }).Task, token, Drawing(), (int)CameraResolution.SelectedItem);
                var completed = await Task.WhenAny(capture, inference);
                session.Cancel();
                try { await completed; }
                finally
                {
                    try { await Task.WhenAll(capture, inference); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                }
            }, showError: false);
        }
        finally
        {
            cameraFeed = null;
            CameraPrivacyButton.Visibility = Visibility.Collapsed;
            ClearCameraPreview();
            RefreshCameraControls();
        }
    }

    private void ShowCameraError(CameraCaptureException error)
    {
        ClearCameraPreview();
        cameraFailed = true;
        CameraStatus.Text = error.Message;
        CameraPrivacyButton.Visibility = error.IsAccessDenied ? Visibility.Visible : Visibility.Collapsed;
        RefreshCameraControls();
    }

    private void ClearCameraPreview()
    {
        CameraImage.Source = null;
        CameraSnapshot.IsEnabled = false;
        NoCameraFrame.Visibility = Visibility.Visible;
    }

    private void RefreshCameraControls()
    {
        var running = predictionActivity == Activity.CameraPredict;
        var stopping = running && predictionOperation?.IsCancellationRequested == true;
        var canSelect = cameraRefresh is null && !stopping;
        CameraDevices.IsEnabled = canSelect && CameraDevices.HasItems;
        RefreshCamerasButton.IsEnabled = canSelect;
        CameraResolution.IsEnabled = CameraFps.IsEnabled = CameraConfidence.IsEnabled = !running;
        CameraActionButton.Content = running
            ? stopping ? T("正在停止…", "Stopping…") : T("停止", "Stop")
            : cameraHasStarted ? T("继续", "Resume") : T("开始识别", "Start prediction");
        CameraActionButton.IsEnabled = running ? !stopping : canSelect && CanStartPrediction &&
            environment is not null && modelPath is not null && CameraDevices.SelectedItem is CameraDevice;
        RetryCameraButton.Visibility = running && !stopping && cameraFailed && CameraDevices.SelectedItem is CameraDevice
            ? Visibility.Visible : Visibility.Collapsed;
    }
}
