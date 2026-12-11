using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class UpdateDialog : DialogWindow
{
    internal const string AcceleratorDownloadUrl = "https://steampp.net/download";
    internal static string AcceleratorLinkText => T("下载 Watt Toolkit", "Download Watt Toolkit");
    internal static string GitHubHelp => T(
        "无法从 GitHub 获取更新。可用 Watt Toolkit（Steam++）开启 GitHub 加速后重试。",
        "Could not get the update from GitHub. Enable GitHub acceleration in Watt Toolkit (Steam++) and try again.");

    private readonly UpdateRelease release;
    private readonly Func<bool> hasUnfinishedAnnotation;
    private readonly Button install = new() { Content = T("下载并重启更新", "Download and restart") };
    private readonly Button cancel = new() { Content = T("稍后", "Later"), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar progressBar = new() { Height = 6, Maximum = 100, Visibility = Visibility.Collapsed };
    private CancellationTokenSource? download;
    private bool closeAfterCancellation;

    public UpdateDialog(UpdateRelease release, Func<bool> hasUnfinishedAnnotation)
    {
        this.release = release;
        this.hasUnfinishedAnnotation = hasUnfinishedAnnotation;
        Title = T("YoloHelper 更新", "YoloHelper update");
        Width = 600;
        Height = 525;
        MinWidth = 460;
        MinHeight = 390;
        ResizeMode = ResizeMode.CanResize;

        var layout = new DockPanel { Margin = new Thickness(22) };
        Content = layout;
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        heading.Children.Add(new TextBlock { Text = T($"发现新版 v{release.Version}", $"Version v{release.Version} available"), FontSize = 25, FontWeight = FontWeights.SemiBold });
        var sizes = release.Delta is { } delta
            ? T($"增量 {delta.DownloadSize / 1048576d:0.0} MB · 完整包 {release.DownloadSize / 1048576d:0.0} MB",
                $"Incremental {delta.DownloadSize / 1048576d:0.0} MB · Full package {release.DownloadSize / 1048576d:0.0} MB")
            : T($"下载大小 {release.DownloadSize / 1048576d:0.0} MB", $"Download {release.DownloadSize / 1048576d:0.0} MB");
        var details = new TextBlock
        {
            Text = T($"当前 v{UpdateService.CurrentVersion} · {sizes}", $"Installed v{UpdateService.CurrentVersion} · {sizes}"),
            Margin = new Thickness(0, 5, 0, 0)
        };
        details.SetResourceReference(StyleProperty, "Hint");
        heading.Children.Add(details);
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);

        var footer = new StackPanel { Margin = new Thickness(0, 13, 0, 0) };
        progressBar.SetResourceReference(ForegroundProperty, "Accent");
        footer.Children.Add(progressBar);
        status.SetResourceReference(StyleProperty, "Hint");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.Margin = new Thickness(0, 5, 0, 8);
        status.Text = T("更新完成后会自动重启。项目和部署环境会保留。", "YoloHelper will restart after the update. Projects and installed environments are kept.");
        footer.Children.Add(status);
        var buttons = new DockPanel { LastChildFill = false };
        var open = new Button { Content = T("查看发布页", "View release") };
        open.Click += (_, _) =>
        {
            try { using var browser = Process.Start(new ProcessStartInfo(release.ReleasePage.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception error) { status.Text = error.Message; }
        };
        buttons.Children.Add(open);
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(choices, Dock.Right);
        install.SetResourceReference(StyleProperty, "PrimaryButton");
        choices.Children.Add(install);
        choices.Children.Add(cancel);
        buttons.Children.Add(choices);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);

        var notes = new DockPanel();
        var label = new TextBlock { Text = T("更新日志", "Release notes"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(label, Dock.Top);
        notes.Children.Add(label);
        var text = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(release.Notes) ? T("此版本未附更新日志。", "This release has no notes.") : release.Notes.Trim(),
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(0), Padding = new Thickness(0)
        };
        AutomationProperties.SetName(text, T("更新日志", "Release notes"));
        notes.Children.Add(text);
        var card = new Border { Child = notes, Padding = new Thickness(14) };
        card.SetResourceReference(StyleProperty, "Card");
        layout.Children.Add(card);

        install.Click += Install_Click;
        cancel.Click += (_, _) => download?.Cancel();
        Closing += CancelOnClose;
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (download is not null) return;
        try { UpdateInstaller.EnsureNoOtherInstance(); }
        catch (InvalidOperationException error)
        {
            status.Text = error.Message;
            return;
        }
        if (hasUnfinishedAnnotation() &&
            !MessageDialog.Confirm(this, Title,
                T("还有未完成的标注或未应用的候选。要放弃草稿并继续更新吗？", "There are unfinished annotations or unapplied suggestions. Discard them and continue with the update?"),
                T("放弃并更新", "Discard and update")))
            return;

        using var cancellation = new CancellationTokenSource();
        download = cancellation;
        install.IsEnabled = false;
        cancel.Content = T("取消下载", "Cancel download");
        cancel.IsCancel = false;
        progressBar.Value = 0;
        progressBar.Visibility = Visibility.Visible;
        status.Text = T("正在下载新版…", "Downloading the update…");
        StagedUpdate? staged = null;
        var handoffComplete = false;
        var downloadingPackage = true;

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(value =>
            {
                if (!downloadingPackage || !ReferenceEquals(download, cancellation)) return;
                progressBar.Value = value.Percent;
                status.Text = value.Percent == 100
                    ? T("正在校验文件并准备更新…", "Verifying files and preparing the update…")
                    : value.Kind switch
                    {
                        UpdateDownloadKind.Incremental => T($"正在下载增量更新… {value.Percent}%", $"Downloading the incremental update… {value.Percent}%"),
                        UpdateDownloadKind.FullFallback => T(
                            $"增量更新不可用，正在下载完整包（{release.DownloadSize / 1048576d:0.0} MB）… {value.Percent}%",
                            $"Incremental update unavailable. Downloading the full package ({release.DownloadSize / 1048576d:0.0} MB)… {value.Percent}%"),
                        _ => T($"正在下载完整更新… {value.Percent}%", $"Downloading the full update… {value.Percent}%")
                    };
            });
            staged = await UpdateService.DownloadAndStageAsync(release, progress, cancellation.Token);
            downloadingPackage = false;
            cancellation.Token.ThrowIfCancellationRequested();
            status.Text = T("校验完成。正在准备重启…", "Verification complete. Preparing to restart…");
            await UpdateInstaller.StartAsync(staged.Directory, cancellation.Token);
            handoffComplete = true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            status.Text = T("已取消更新。", "Update canceled.");
        }
        catch (Exception error)
        {
            ShowInstallFailure(error, downloadingPackage);
        }
        finally
        {
            if (staged is not null) UpdateService.DeleteStage(staged.Directory);
            download = null;
        }

        if (handoffComplete) DialogResult = true;
        else if (closeAfterCancellation) Close();
        else
        {
            progressBar.Visibility = Visibility.Collapsed;
            install.IsEnabled = true;
            cancel.Content = T("稍后", "Later");
            cancel.IsCancel = true;
        }
    }

    private void ShowInstallFailure(Exception error, bool downloadingPackage)
    {
        if (downloadingPackage && UpdateService.IsGitHubUnavailable(error))
        {
            status.Text = GitHubHelp + " ";
            var link = new Hyperlink(new Run(AcceleratorLinkText)) { NavigateUri = new Uri(AcceleratorDownloadUrl) };
            link.SetResourceReference(ForegroundProperty, "Accent");
            link.Click += (_, _) => OpenAcceleratorPage(this);
            status.Inlines.Add(link);
            status.Inlines.Add(new Run("\n" + error.Message));
            return;
        }
        status.Text = T($"更新未完成。{error.Message} 可重试或从发布页下载。", $"Could not finish the update. {error.Message} Try again or download it from the release page.");
    }

    internal static void OpenAcceleratorPage(Window owner)
    {
        try { using var browser = Process.Start(new ProcessStartInfo(AcceleratorDownloadUrl) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageDialog.ShowNotice(owner, AcceleratorLinkText,
                T($"无法打开浏览器。可手动访问 {AcceleratorDownloadUrl}。", $"Could not open the browser. Visit {AcceleratorDownloadUrl} manually."),
                warning: true);
        }
    }

    private void CancelOnClose(object? sender, CancelEventArgs e)
    {
        if (download is null) return;
        e.Cancel = true;
        closeAfterCancellation = true;
        download.Cancel();
    }
}
