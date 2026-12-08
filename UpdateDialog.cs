using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class UpdateDialog : Window
{
    private readonly UpdateRelease release;
    private readonly Func<bool> hasUnfinishedAnnotation;
    private readonly Button install = new() { Content = "下载并重启更新" };
    private readonly Button cancel = new() { Content = "稍后", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar progressBar = new() { Height = 6, Maximum = 100, Visibility = Visibility.Collapsed };
    private CancellationTokenSource? download;
    private bool closeAfterCancellation;

    public UpdateDialog(UpdateRelease release, Func<bool> hasUnfinishedAnnotation)
    {
        this.release = release;
        this.hasUnfinishedAnnotation = hasUnfinishedAnnotation;
        Title = "YoloHelper 更新";
        Icon = Application.Current.MainWindow?.Icon;
        Width = 600;
        Height = 495;
        MinWidth = 460;
        MinHeight = 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Canvas");

        var layout = new DockPanel { Margin = new Thickness(20) };
        Content = layout;
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        heading.Children.Add(new TextBlock { Text = $"发现新版 v{release.Version}", FontSize = 25, FontWeight = FontWeights.SemiBold });
        var details = new TextBlock { Text = $"当前 v{UpdateService.CurrentVersion}  ·  下载大小 {release.DownloadSize / 1048576d:0.0} MB", Margin = new Thickness(0, 5, 0, 0) };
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
        status.Text = "更新完成后会自动重启。项目和部署环境会保留。";
        footer.Children.Add(status);
        var buttons = new DockPanel { LastChildFill = false };
        var open = new Button { Content = "查看发布页" };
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
        var label = new TextBlock { Text = "更新日志", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(label, Dock.Top);
        notes.Children.Add(label);
        var text = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(release.Notes) ? "此版本未附更新日志。" : release.Notes.Trim(),
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(0), Padding = new Thickness(0)
        };
        AutomationProperties.SetName(text, "更新日志");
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
        if (hasUnfinishedAnnotation() &&
            MessageBox.Show(this, "还有未完成的标注或未应用的候选。要放弃草稿并继续更新吗？", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        using var cancellation = new CancellationTokenSource();
        download = cancellation;
        install.IsEnabled = false;
        cancel.Content = "取消下载";
        cancel.IsCancel = false;
        progressBar.Value = 0;
        progressBar.Visibility = Visibility.Visible;
        status.Text = "正在下载新版…";
        StagedUpdate? staged = null;
        var handoffComplete = false;
        var downloadingPackage = true;

        try
        {
            var progress = new Progress<int>(value =>
            {
                if (!downloadingPackage || !ReferenceEquals(download, cancellation)) return;
                progressBar.Value = value;
                status.Text = value < 100 ? $"正在下载新版… {value}%" : "正在校验文件并准备更新…";
            });
            staged = await UpdateService.DownloadAndStageAsync(release, progress, cancellation.Token);
            downloadingPackage = false;
            cancellation.Token.ThrowIfCancellationRequested();
            status.Text = "校验完成。正在准备重启…";
            await UpdateInstaller.StartAsync(staged.Directory, cancellation.Token);
            handoffComplete = true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            status.Text = "已取消更新。";
        }
        catch (Exception error)
        {
            status.Text = $"更新未完成。{error.Message} 可重试或从发布页下载。";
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
            cancel.Content = "稍后";
            cancel.IsCancel = true;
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
