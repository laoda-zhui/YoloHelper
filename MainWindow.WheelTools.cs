using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private void ShowWheelHelp(EnvironmentService.WheelFailure failure)
    {
        var dialog = new DialogWindow { Owner = this, Title = T("手动下载 PyTorch", "Manual PyTorch download"),
            Width = 530, SizeToContent = SizeToContent.Height };
        var panel = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = panel;
        panel.Children.Add(new TextBlock { Text = failure.Message, TextWrapping = TextWrapping.Wrap });
        foreach (var package in failure.Packages)
        {
            var link = new Button { Content = package.FileName, Margin = new Thickness(0, 10, 0, 0) };
            link.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(package.Sources[^1]) { UseShellExecute = true }); }
                catch (Exception error) { ShowError(error.Message); }
            };
            panel.Children.Add(link);
        }
        var copy = new Button { Content = T("复制下载链接", "Copy download links"), Margin = new Thickness(0, 10, 0, 0) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(string.Join("\r\n", failure.Packages.SelectMany(p => p.Sources))); }
            catch (Exception error) { ShowError(error.Message); }
        };
        panel.Children.Add(copy);
        var import = new Button { Content = T("导入安装包", "Import wheels"), Margin = new Thickness(0, 10, 0, 0) };
        import.SetResourceReference(StyleProperty, "PrimaryButton");
        import.Click += (_, _) => dialog.DialogResult = true;
        panel.Children.Add(import);
        if (dialog.ShowDialog() == true)
            Dispatcher.InvokeAsync(() => WheelTools_Click(import, new RoutedEventArgs()), System.Windows.Threading.DispatcherPriority.Background);
    }

    private async void WheelTools_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || settings.Root.Length == 0) return;
        int? choice = null;
        if (sender == DownloadWheels)
        {
            var dialog = new DialogWindow { Owner = this, Title = T("下载 PyTorch 安装包", "Download PyTorch wheels"),
                Width = 490, SizeToContent = SizeToContent.Height };
            var panel = new StackPanel { Margin = new Thickness(20) };
            dialog.Content = panel;
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = T(
                "请选择目标电脑的版本。不确定时可选 CPU。仅下载 torch 和 torchvision，其他依赖仍需准备。CUDA 版可能需要数 GB 空间。",
                "Choose the target PC’s build. Use CPU if unsure. Only torch and torchvision are included. CUDA builds may require several GB.") });
            var versions = new ComboBox { ItemsSource = EnvironmentService.WheelOptions, SelectedIndex = 0, Margin = new Thickness(0, 14, 0, 14) };
            panel.Children.Add(versions);
            var save = new Button { Content = T("选择保存位置", "Choose destination"), IsDefault = true };
            save.SetResourceReference(StyleProperty, "PrimaryButton");
            save.Click += (_, _) => dialog.DialogResult = true;
            panel.Children.Add(save);
            if (dialog.ShowDialog() != true) return;
            choice = versions.SelectedIndex;
        }
        var picker = new OpenFolderDialog { Title = choice.HasValue ? T("选择保存位置", "Choose destination")
            : T("选择包含 torch 和 torchvision 的文件夹", "Select the folder containing torch and torchvision") };
        if (picker.ShowDialog(this) != true) return;
        string folder = picker.FolderName;
        await DoAsync(Activity.Verify, async ct =>
        {
            var service = new EnvironmentService(settings.Root);
            var stage = choice.HasValue ? T("正在下载 PyTorch 安装包", "Downloading PyTorch wheels") : T("正在校验安装包", "Verifying packages");
            ShowEnvironmentProgress(stage);
            var output = await Task.Run(() => service.TransferWheelsAsync(folder, choice, LogDeploy,
                (name, n) => Dispatcher.InvokeAsync(() => { if (operation?.Token == ct) ShowEnvironmentProgress(name, n); }), ct), ct);
            StatusLine.Text = choice.HasValue ? T("安装包已保存", "Packages saved") : T("导入成功，请重新部署环境", "Imported. Run setup again.");
            LogDeploy(output);
            MessageDialog.ShowNotice(this, StatusLine.Text, choice.HasValue
                ? T($"将这个文件夹复制到目标电脑，选择「环境工具 → 导入 PyTorch 安装包」。\n{output}",
                    $"Copy this folder to the target PC and select Tools → Import PyTorch wheels.\n{output}")
                : T($"校验通过。请点击「一键部署环境」或「修复环境」。\n{output}", $"Verified. Run setup or repair the environment.\n{output}"));
        });
    }
}
