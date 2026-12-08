using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private CancellationTokenSource? updateCheck;
    private UpdateRelease? pendingUpdate;
    private bool updateDialogOpen;
    private bool windowClosed;

    private bool manualUpdateRequested;

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        SettingsMenu.PlacementTarget = SettingsButton;
        SettingsMenu.IsOpen = true;
    }

    private void SettingsMenu_Opened(object sender, RoutedEventArgs e)
    {
        InstalledVersionItem.Header = T($"当前版本 v{UpdateService.CurrentVersion}", $"Installed version v{UpdateService.CurrentVersion}");
        var preference = Enum.IsDefined(settings.Language) ? settings.Language : UiLanguage.Windows;
        foreach (MenuItem item in LanguageMenu.Items)
            item.IsChecked = (UiLanguage)item.Tag == preference;
    }

    private void SettingsMenu_Closed(object sender, RoutedEventArgs e) => ScheduleUpdatePrompt();

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        await CheckForUpdatesAsync(manual: true);
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var preference = (UiLanguage)((MenuItem)sender).Tag;
        var previous = settings.Language;
        if (preference == previous) return;

        settings.Language = preference;
        try
        {
            settings.Save();
            StatusLine.Text = T("语言偏好已保存，重启 YoloHelper 后生效。",
                "Language preference saved. Restart YoloHelper to apply it.");
        }
        catch (Exception error)
        {
            settings.Language = previous;
            ShowError(T($"未能保存语言偏好。{error.Message}", $"Could not save your language preference. {error.Message}"));
        }
    }

    private void ProjectPage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo("https://github.com/laoda-zhui/YoloHelper") { UseShellExecute = true });
        }
        catch (Exception error)
        {
            ShowError(T($"无法打开项目主页。{error.Message}", $"Could not open the project page. {error.Message}"));
        }
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (updateDialogOpen || windowClosed) return;
        if (manual)
        {
            if (pendingUpdate is not null && operation is null)
            {
                ScheduleUpdatePrompt();
                return;
            }
            manualUpdateRequested = true;
            StatusLine.Text = T("正在检查 GitHub Releases。", "Checking GitHub Releases…");
        }
        if (updateCheck is not null) return;
        using var cancellation = new CancellationTokenSource();
        updateCheck = cancellation;
        var title = T("检查更新", "Check for updates");

        try
        {
            var release = await UpdateService.CheckAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            pendingUpdate = release;
            if (release is null && manualUpdateRequested)
            {
                MessageBox.Show(this, T($"当前版本为 v{UpdateService.CurrentVersion}，已是最新版本。",
                    $"YoloHelper v{UpdateService.CurrentVersion} is up to date."), title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (release is not null && manualUpdateRequested && operation is not null)
            {
                MessageBox.Show(this, T($"发现新版 v{release.Version}。当前操作完成后会显示更新详情。",
                    $"Version v{release.Version} is available. Update details will appear when the current operation finishes."), title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (manualUpdateRequested && !windowClosed)
                ShowError(T($"无法检查更新。{error.Message}", $"Could not check for updates. {error.Message}"), title);
        }
        finally
        {
            updateCheck = null;
            if (!windowClosed)
            {
                if (manualUpdateRequested && StatusLine.Text == T("正在检查 GitHub Releases。", "Checking GitHub Releases…"))
                    StatusLine.Text = "";
                ScheduleUpdatePrompt();
            }
            manualUpdateRequested = false;
        }
    }

    private void ScheduleUpdatePrompt()
    {
        if (pendingUpdate is null || windowClosed || closeAfterOperation) return;
        _ = Dispatcher.InvokeAsync(ShowUpdatePrompt, DispatcherPriority.ApplicationIdle);
    }

    private void ShowUpdatePrompt()
    {
        if (pendingUpdate is not { } release || windowClosed || closeAfterOperation || !IsActive || !IsEnabled || capturing || SettingsMenu.IsOpen ||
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
