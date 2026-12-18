using System.Windows;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private ModelWeights? SelectedWeights =>
        project is { } p && ModelFamily.SelectedItem is string family && ModelSize.SelectedItem is string size &&
        initialWeight == null && (family == "YOLOv8" || p.Task == YoloTask.Detect)
            ? new(settings.Root, family, size, p.Task) : null;

    private bool RequiresEnvironmentCheck(ModelWeights choice) =>
        !IsCloud && choice.TaskType == YoloTask.Detect && environment?.Checks?.Error(CurrentDevice, choice.Family) is { Length: > 0 };

    private void RefreshWeightChoice()
    {
        var choice = SelectedWeights;
        ModelSize.IsEnabled = initialWeight == null && operation == null;
        ModelFamily.IsEnabled = ModelSize.IsEnabled && project?.Task == YoloTask.Detect;
        WeightButton.Visibility = choice == null ? Visibility.Collapsed : Visibility.Visible;
        if (choice == null) return;
        WeightButton.IsEnabled = !IsBusy;
        if (RequiresEnvironmentCheck(choice))
        {
            WeightButton.Content = T("查看环境", "Check setup");
            WeightButton.ToolTip = T("此系列未通过当前设备的检测。", "This family failed the check on the selected device.");
            return;
        }
        WeightButton.Content = choice.Cached ? T("校验本地权重", "Verify weights") : T("下载权重", "Download weights");
        WeightButton.ToolTip = choice.Filename + " · " + T("只准备当前规格，训练前自动校验。", "Only this variant is prepared. Verified before training.");
    }

    private async void Weight_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedWeights is { } weights && RequiresEnvironmentCheck(weights))
            Navigate("deploy");
        else
            await PrepareSelectedAsync(false);
    }

    private async Task<bool> PrepareSelectedAsync(bool training)
    {
        if (SelectedWeights is not { } weights) return false;
        bool ready = false;
        await DoAsync(Activity.Weights, async ct =>
        {
            TrainSetup.IsEnabled = false;
            TrainProgress.Maximum = 100;
            TrainProgress.Value = 0;
            TrainDetails.Text = T($"正在校验 {weights.Filename}", $"Verifying {weights.Filename}");
            var file = await weights.FindAsync(ct);
            if (file == null)
            {
                ct.ThrowIfCancellationRequested();
                var message = T($"仅下载 {weights.Filename}，其他版本不会安装。校验后可离线复用。",
                    $"Only {weights.Filename} will be downloaded, verified and available offline.");
                if (weights.Cached) message += T(" 本地文件校验失败，将保留原文件。", " Invalid local file will be preserved.");
                if (!MessageDialog.Confirm(this, T("按需下载模型", "Download model"), message + "\n\n" + weights.Target,
                    training ? T("下载并训练", "Download and train") : T("下载", "Download")))
                {
                    TrainDetails.Text = StatusLine.Text = T("已取消下载。", "Download canceled.");
                    return;
                }
                ShowCurves(false);
                var progress = new Progress<int?>(percent =>
                {
                    if (operation?.Token != ct || ct.IsCancellationRequested || ready) return;
                    TrainProgress.IsIndeterminate = percent == null;
                    TrainProgress.Value = percent ?? 0;
                    TrainDetails.Text = weights.Filename + " · " + (percent == null ? T("连接中…","Connecting…") : $"{percent}%");
                });
                try { file = await weights.InstallAsync(LogTrain, progress, ct); }
                finally { TrainProgress.IsIndeterminate = false; }
            }
            ct.ThrowIfCancellationRequested();
            ready = true;
            TrainProgress.Value = 100;
            TrainDetails.Text = StatusLine.Text = T($"模型已就绪 · {weights.Filename}", $"Model ready · {weights.Filename}");
            LogTrain(TrainDetails.Text + " · " + file);
            if (!training) ShowSuccess(TrainDetails.Text);
        });
        return ready;
    }
}
