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
        "更新站和 GitHub 均未能提供更新。请检查网络，或使用 Watt Toolkit（Steam++）开启 GitHub 加速后重试。",
        "The update site and GitHub were unavailable. Check your connection or enable GitHub acceleration in Watt Toolkit (Steam++) and retry.");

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
        Width = 630;
        Height = 525;
        MinWidth = 510;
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
            Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap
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
        status.Text = T($"已验证发布签名 · {SourceName(release.Source)}\n更新后自动重启，保留项目和部署环境。",
            $"Release signature verified · {SourceName(release.Source)}\nYoloHelper will restart. Projects and environments are kept.");
        footer.Children.Add(status);
        var buttons = new DockPanel { LastChildFill = false };
        var url = release.Source == UpdateSource.EdgeOne ? UpdateService.UpdateWebsite : release.ReleasePage.AbsoluteUri;
        var open = new Button
        {
            Content = release.Source == UpdateSource.EdgeOne ? T("下载中心", "Downloads") : "GitHub",
            ToolTip = url
        };
        open.Click += (_, _) =>
        {
            try
            {
                using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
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

    private static string SourceName(UpdateSource source) => source == UpdateSource.EdgeOne
        ? T("更新站", "Update site") : "GitHub";

    internal static string DescribeProgress(UpdateDownloadProgress value, long fullSize)
    {
        var via = SourceName(value.Source);
        if (value.TotalFiles > 0)
            return T($"正在准备并校验文件… {value.VerifiedFiles} / {value.TotalFiles}",
                $"Preparing and verifying files… {value.VerifiedFiles} / {value.TotalFiles}");
        if (value.Percent == 100) return T("正在校验文件并准备更新…", "Verifying files and preparing the update…");
        if (value.Retrying) return T($"{via} · 正在重试未完成的下载… {value.Percent}%",
            $"{via} · Retrying an incomplete download… {value.Percent}%");
        var action = value.Kind switch
        {
            UpdateDownloadKind.Incremental => T("增量更新", "Incremental update"),
            UpdateDownloadKind.FullFallback => T($"增量不可用，改用完整包（{fullSize / 1048576d:0.0} MB）",
                $"Using the full package ({fullSize / 1048576d:0.0} MB) after a failed patch"),
            _ => T("完整更新", "Full update")
        };
        return $"{via} · {action}   {value.Percent}%";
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
        cancel.Content = T("取消更新", "Cancel update");
        cancel.IsCancel = false;
        progressBar.Value = 0;
        progressBar.IsIndeterminate = false;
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
                progressBar.Value = value.TotalFiles > 0 ? 100d * value.VerifiedFiles / value.TotalFiles : value.Percent;
                status.Text = DescribeProgress(value, release.DownloadSize);
            });
            staged = await UpdateService.DownloadAndStageAsync(release, progress, cancellation.Token);
            downloadingPackage = false;
            cancellation.Token.ThrowIfCancellationRequested();
            status.Text = T("校验完成。正在准备重启…", "Verification complete. Preparing to restart…");
            progressBar.IsIndeterminate = true;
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
        if (downloadingPackage && UpdateService.IsUpdateNetworkFailure(error))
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
