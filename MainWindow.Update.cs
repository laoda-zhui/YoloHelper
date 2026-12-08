using System.Windows;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private CancellationTokenSource? updateCheck;
    private UpdateRelease? pendingUpdate;
    private bool updateDialogOpen;
    private bool windowClosed;

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(manual: true);

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (updateCheck is not null || updateDialogOpen || windowClosed) return;
        using var cancellation = new CancellationTokenSource();
        updateCheck = cancellation;
        CheckUpdatesButton.IsEnabled = false;
        CheckUpdatesButton.ToolTip = "正在检查更新";
        if (manual) StatusLine.Text = "正在检查 GitHub Releases。";

        try
        {
            var release = await UpdateService.CheckAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            pendingUpdate = release;
            if (release is null && manual)
            {
                MessageBox.Show(this, $"当前版本为 v{UpdateService.CurrentVersion}，已是最新版本。", "检查更新",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (release is not null && manual && operation is not null)
            {
                MessageBox.Show(this, $"发现新版 v{release.Version}。当前操作完成后会显示更新详情。", "检查更新",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (manual && !windowClosed) ShowError($"无法检查更新。{error.Message}", "检查更新");
        }
        finally
        {
            updateCheck = null;
            if (!windowClosed)
            {
                CheckUpdatesButton.IsEnabled = true;
                CheckUpdatesButton.ToolTip = $"检查更新 · 当前 v{UpdateService.CurrentVersion}";
                if (manual && StatusLine.Text == "正在检查 GitHub Releases。") StatusLine.Text = "";
                ScheduleUpdatePrompt();
            }
        }
    }

    private void ScheduleUpdatePrompt()
    {
        if (pendingUpdate is null || windowClosed || closeAfterOperation) return;
        _ = Dispatcher.InvokeAsync(ShowUpdatePrompt, DispatcherPriority.ApplicationIdle);
    }

    private void ShowUpdatePrompt()
    {
        if (pendingUpdate is not { } release || windowClosed || closeAfterOperation || !IsActive || !IsEnabled || capturing ||
            operation is not null || updateDialogOpen) return;

        pendingUpdate = null;
        updateDialogOpen = true;
        try
        {
            var dialog = new UpdateDialog(release, () => annotation.HasUnfinishedWork) { Owner = this };
            if (dialog.ShowDialog() == true) Close();
        }
        finally { updateDialogOpen = false; }
    }
}
