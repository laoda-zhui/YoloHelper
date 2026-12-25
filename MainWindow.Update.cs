using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private CancellationTokenSource? updateCheck;
    private string? pendingUpdateId;
    private CancellationTokenSource? statsRequest;

    internal void UpdateCompleted(string id)
    {
        if (windowClosed || settings.ShareUpdateSuccess == false) return;
        pendingUpdateId = id;
        if (settings.ShareUpdateSuccess == true) SendUpdateSuccess();
        else UpdateConsent.Visibility = Visibility.Visible;
    }

    private void DeclineUpdateStats(object sender, RoutedEventArgs e) => SetUpdateSharing(false);
    private void AcceptUpdateStats(object sender, RoutedEventArgs e) => SetUpdateSharing(true);
    private void ShareUpdates_Click(object sender, RoutedEventArgs e) => SetUpdateSharing(ShareUpdates.IsChecked == true);

    private void SetUpdateSharing(bool enabled)
    {
        UpdateConsent.Visibility = Visibility.Collapsed;
        ShareUpdates.IsChecked = settings.ShareUpdateSuccess = enabled;
        SaveSettings();
        if (enabled) SendUpdateSuccess();
        else
        {
            pendingUpdateId = null;
            statsRequest?.Cancel();
        }
    }

    private async void SendUpdateSuccess()
    {
        if (pendingUpdateId is not { } id) return;
        pendingUpdateId = null;
        using var cancellation = new CancellationTokenSource();
        statsRequest = cancellation;
        try { await UpdateStats.SendAsync(id, cancellation.Token); }
        finally { statsRequest = null; }
    }

    private UpdateRelease? pendingUpdate;
    private bool updateDialogOpen;
    private bool windowClosed;

    private bool manualUpdateRequested;

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        SettingsMenu.PlacementTarget = SettingsButton;
        SettingsMenu.IsOpen = true;
    }

    private void SettingsMenu_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab) return;
        var items = SettingsMenu.Items.OfType<MenuItem>().ToArray();
        var index = Array.FindIndex(items, item => item.IsKeyboardFocusWithin);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            index = index <= 0 ? items.Length - 1 : index - 1;
        else
            index = (index + 1) % items.Length;
        items[index].Focus();
        e.Handled = true;
    }

    private void SettingsMenu_Closed(object sender, RoutedEventArgs e) => ScheduleUpdatePrompt();

    private async void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        await Dispatcher.Yield(DispatcherPriority.Input);
        SyncSettingsLanguage();
        Navigate("settings");
        if (SettingsSections.SelectedIndex < 0) SettingsSections.SelectedIndex = 0;
        if (SettingsSections.SelectedItem is ListBoxItem item) item.Focus();
    }

    private void SettingsSections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GeneralSettings.Visibility = SettingsSections.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSettings.Visibility = SettingsSections.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        AboutSettings.Visibility = SettingsSections.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        SponsorSettings.Visibility = SettingsSections.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        await CheckForUpdatesAsync(manual: true);
    }

    private async void Feedback_Click(object sender, RoutedEventArgs e)
    {
        await Dispatcher.Yield(DispatcherPriority.Input);
        if (!windowClosed) new FeedbackDialog(currentModule: PageTitle.Text) { Owner = this }.ShowDialog();
    }

    private void SyncSettingsLanguage()
    {
        var preference = Enum.IsDefined(settings.Language) ? settings.Language : UiLanguage.Windows;
        SettingsLanguage.SelectionChanged -= SettingsLanguage_SelectionChanged;
        SettingsLanguage.SelectedItem = SettingsLanguage.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, preference));
        SettingsLanguage.SelectionChanged += SettingsLanguage_SelectionChanged;
    }

    private void SettingsLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SettingsLanguage.SelectedItem is not ComboBoxItem { Tag: UiLanguage preference }) return;
        var previous = settings.Language;
        if (preference == previous) return;

        settings.Language = preference;
        try
        {
            settings.Save();
            SettingsLanguageStatus.Text = T("语言偏好已保存，重启 YoloHelper 后生效。",
                "Language preference saved. Restart YoloHelper to apply it.");
        }
        catch (Exception error)
        {
            settings.Language = previous;
            SyncSettingsLanguage();
            ShowError(T($"未能保存语言偏好。{error.Message}", $"Could not save your language preference. {error.Message}"));
        }
    }

    private void SettingsLanguage_DropDownClosed(object? sender, EventArgs e) => ScheduleUpdatePrompt();

    private void OpenLicenses_Click(object sender, RoutedEventArgs e) =>
        OpenInWindows(Path.Combine(AppContext.BaseDirectory, "licenses"));

    private void DownloadCenter_Click(object sender, RoutedEventArgs e) =>
        OpenInWindows(UpdateService.UpdateWebsite);

    private void CopyDownloadLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(UpdateService.UpdateWebsite);
            ShowSuccess(T("下载中心网址已复制", "Download link copied"));
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ShowError(T($"剪贴板暂时不可用。请稍后再试。\n{UpdateService.UpdateWebsite}",
                $"The clipboard is temporarily unavailable. Try again later.\n{UpdateService.UpdateWebsite}"));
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
            if (pendingUpdate is not null && !IsBusy)
            {
                ScheduleUpdatePrompt();
                return;
            }
            manualUpdateRequested = true;
            StatusLine.Text = T("正在检查软件更新…", "Checking for updates…");
        }
        if (updateCheck is not null) return;
        using var cancellation = new CancellationTokenSource();
        updateCheck = cancellation;
        var title = T("检查更新", "Check for updates");

        try
        {
            var release = await UpdateService.CheckAsync(cancellation.Token, manual);
            if (cancellation.IsCancellationRequested) return;
            pendingUpdate = release;
            if (release is null && manualUpdateRequested)
            {
                MessageDialog.ShowNotice(this, title, T($"当前版本为 v{UpdateService.CurrentVersion}，已是最新版本。",
                    $"YoloHelper v{UpdateService.CurrentVersion} is up to date."));
            }
            else if (release is not null && manualUpdateRequested && IsBusy)
            {
                MessageDialog.ShowNotice(this, title, T($"发现新版 v{release.Version}。当前操作完成后会显示更新详情。",
                    $"Version v{release.Version} is available. Update details will appear when the current operation finishes."));
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (manualUpdateRequested && !windowClosed && UpdateService.IsUpdateNetworkFailure(error))
            {
                if (MessageDialog.Confirm(this, title, $"{UpdateDialog.GitHubHelp}\n\n{error.Message}",
                    UpdateDialog.AcceleratorLinkText, T("关闭", "Close"))) UpdateDialog.OpenAcceleratorPage(this);
            }
            else if (manualUpdateRequested && !windowClosed)
                ShowError(T($"无法检查更新。{error.Message}", $"Could not check for updates. {error.Message}"), title);
        }
        finally
        {
            updateCheck = null;
            if (!windowClosed)
            {
                if (manualUpdateRequested && StatusLine.Text == T("正在检查软件更新…", "Checking for updates…"))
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
        if (pendingUpdate is not { } release || windowClosed || closeAfterOperation || !IsActive || !IsEnabled || capturing || screenshotDialog is not null || SettingsMenu.IsOpen ||
            SettingsLanguage.IsDropDownOpen ||
            IsBusy || updateDialogOpen || trainingReportOpen) return;

        pendingUpdate = null;
        updateDialogOpen = true;
        try
        {
            var dialog = new UpdateDialog(release, () => annotation.HasPendingProjectWork) { Owner = this };
            if (dialog.ShowDialog() == true) Close();
        }
        finally { updateDialogOpen = false; }
    }
}
