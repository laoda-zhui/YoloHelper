using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Microsoft.Win32;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private DateTimeOffset? lastCheckUtc;
    private string LastCheckText => lastCheckUtc is { } time
        ? T($"上次检测 {time.LocalDateTime:g}", $"Last checked {time.LocalDateTime:g}") : "";

    private async Task RestoreOrCheckEnvironmentAsync()
    {
        var service = new EnvironmentService(settings.Root);
        if (service.RestoreCheck(settings.ExistingPython) is not { } saved)
        {
            await VerifyAsync();
            return;
        }
        environment = saved.Status;
        cudaAvailable = saved.CudaAvailable;
        lastCheckUtc = saved.CheckedUtc;
        RefreshControls();
        LogDeploy(T($"已复用环境检测结果 · {LastCheckText}", $"Reused environment check · {LastCheckText}"));
    }

    private void RememberCheck(EnvironmentService service)
    {
        var now = DateTimeOffset.UtcNow;
        lastCheckUtc = environment == null ? null : now;
        service.SaveCheck(environment, settings.ExistingPython, cudaAvailable, now);
    }

    private void RefreshModelChecks(bool checking)
    {
        if (FamilyChecks.Children.Count == 0)
            foreach (var family in ModelWeights.Families)
                FamilyChecks.Children.Add(new Border
                {
                    Tag = family, Margin = new Thickness(3, 0, 3, 0), CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(0, 5, 0, 5),
                    Child = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }
                });

        var checks = checking ? null : environment?.Checks;
        string device = CurrentDevice;
        CheckDevice.Text = checking ? T("检测中…", "Checking…") : checks == null ? T("待检测", "Not tested")
            : (device == "cpu" ? "CPU" : $"CUDA {device}") + " · n";
        foreach (Border badge in FamilyChecks.Children)
        {
            var family = (string)badge.Tag;
            var error = checks?.Error(device, family);
            var label = (TextBlock)badge.Child;
            label.Text = (error switch { null => "–", "" => "✓", _ => "!" }) + "  " + family;
            label.SetResourceReference(ForegroundProperty, error switch { null => "Muted", "" => "SuccessInk", _ => "Warning" });
            badge.SetResourceReference(BackgroundProperty, error switch { null => "Canvas", "" => "SuccessSurface", _ => "WarningSurface" });
            string detail = error switch
            {
                null => checking ? T("正在检测环境", "Checking environment") : T("点击「环境检测」验证模型。", "Select Check environment to test models."),
                "" => T("已通过前向与反向计算。未下载权重。", "Forward and backward passes succeeded. No weight download required."),
                _ => error
            };
            badge.ToolTip = checks == null ? detail : $"{family}n · {DeviceName(device)}\n{detail}";
            AutomationProperties.SetName(badge, $"{family} · {detail}");
        }
    }

    private bool CheckTrainingFamily(TrainingConfig job)
    {
        if (job.Imported || project?.Task != Data.YoloTask.Detect || environment?.Checks is not { } checks) return true;
        var device = CurrentDevice;
        var error = checks.Error(device, job.Family);
        if (error == "") return true;
        var tip = device != "cpu" && checks.Error("cpu", job.Family) == ""
            ? T("CPU 已通过检测。可以在环境部署页勾选使用 CPU，或释放显存后重新检测。", "CPU passed. Select CPU in Environment setup or free GPU memory and check again.")
            : T("请重新检测，或在环境部署页修复或切换环境。", "Run the check again, repair the managed environment or choose another interpreter.");
        if (MessageDialog.Confirm(this, T("模型兼容性检查未通过", "Model compatibility check failed"),
            $"{job.Family}n · {DeviceName(device)}\n{tip}\n\n{error}", T("查看环境", "Environment setup")))
            Navigate("deploy");
        return false;
    }

    private static string Advice(string message)
    {
        string s = message.ToLowerInvariant();
        if (s.Contains("cuda out of memory") || s.Contains("cudaerroroutofmemory"))
            return T("显存不足。先减小批量和图片尺寸，或关闭其他占用显卡的程序。", "Reduce batch size and image size or close other GPU applications.");
        if (s.Contains("modulenotfounderror") || s.Contains("no module named"))
            return T("当前解释器缺少组件。请核对所选 Python 路径并重新检测环境。", "A dependency is missing. Check the selected Python path and run the environment check.");
        if (s.Contains("dll load failed") || s.Contains("winerror 126") || s.Contains("torchvision::nms"))
            return T("检查 VC++ x64 运行库和 PyTorch、torchvision 版本兼容性，再修复环境。", "Check the VC++ x64 runtime and matching PyTorch and torchvision versions.");
        if (s.Contains("no space left") || s.Contains("winerror 112") || s.Contains("磁盘空间不足"))
            return T("检查工作目录和临时目录所在磁盘，可在项目页的存储管理中清理缓存。", "Check workspace and temporary disk space. Review cache cleanup under Projects.");
        if (s.Contains("permissionerror") || s.Contains("access is denied") || s.Contains("winerror 5"))
            return T("关闭占用文件的程序，确认当前账户能写入目标目录。", "Close applications using the files and check folder write permissions.");
        if (s.Contains("timed out") || s.Contains("readtimeout") || s.Contains("connectionerror"))
            return T("检查网络和代理设置。部署时也可以导入离线环境。", "Check the network and proxy settings. You can also import an offline environment.");
        return "";
    }

    private static string Explain(string message) => Advice(message) is {Length: >0} hint ? $"{hint}\n\n{message}" : message;

    private void Health_Click(object sender, RoutedEventArgs e)
    {
        var title = T("环境健康报告", "Environment health report");
        try
        {
            var path = environment?.PythonExecutable ?? environmentIssue?.Python ?? settings.ExistingPython ?? "—";
            var space = WorkspaceStorage.Size(new DriveInfo(Path.GetPathRoot(settings.Root)!).AvailableFreeSpace);
            string check = environment?.Description ?? environmentIssue?.Details ?? T("尚未找到可用环境，请先点击环境检测。", "Run the environment check to find a usable interpreter.");
            string report = $"YoloHelper {UpdateService.CurrentVersion} · {DateTime.Now:g}\n\n{check}\n\nPython · {path}\n" +
                T($"计算设备 · {(environment == null ? "—" : DeviceName(CurrentDevice))}\n工作目录 · {settings.Root}\n可用空间 · {space}",
                  $"Compute · {(environment == null ? "—" : DeviceName(CurrentDevice))}\nWorkspace · {settings.Root}\nFree space · {space}");
            if (lastCheckUtc != null) report += "\n" + LastCheckText;
            if (environment?.Checks is { } checks) report += "\n\n" + checks.Report(environment.Device);
            if (environment?.DriverAdvice is { } advice) report += "\n\n" + advice;
            var tip = Advice(setupOutput.Latest);
            if (environment == null && tip.Length > 0) report += "\n\n" + tip;
            if (!MessageDialog.Confirm(this,title,report,T("保存报告", "Save report"),T("关闭", "Close"))) return;
            var picker = new SaveFileDialog { FileName = "YoloHelper-health.txt", Filter = "Text (*.txt)|*.txt" };
            if (picker.ShowDialog(this) == true)
            {
                File.WriteAllText(picker.FileName, report);
                ShowSuccess(T("报告已保存", "Report saved"));
            }
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private async void Offline_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || settings.Root.Length == 0) return;
        bool create = sender == CreateOffline;
        var source = environment;
        string path;
        if (create)
        {
            if (source == null || !EnvironmentService.CanPack(source))
            {
                ShowError(T("请先检测并选择可用的独立 Conda 环境。", "Check and select a standalone Conda environment first."));
                return;
            }
            if (!MessageDialog.Confirm(this,T("制作离线包", "Create offline package"),
                T($"将打包整个环境，可能包含个人配置和第三方组件。请检查内容及许可后再分享。制作需联网下载工具，并预留数 GB 空间。\n{source.Prefix}",
                $"The entire environment may include personal settings and third-party packages. Review contents and licenses before sharing. Packaging downloads tools and may require several GB.\n{source.Prefix}"),
                T("选择保存位置","Choose folder"))) return;
            var picker = new OpenFolderDialog();
            if (picker.ShowDialog(this) != true) return;
            path = picker.FolderName;
        }
        else
        {
            var picker = new OpenFileDialog { Filter = "YoloHelper (*.zip)|*.zip", Title = T("选择离线环境 ZIP", "Select offline environment ZIP") };
            if (picker.ShowDialog(this) != true) return;
            path = picker.FileName;
            if (!MessageDialog.Confirm(this, T("仅导入可信环境", "Only import trusted environments"),
                T($"导入会执行包内的 Python 和脚本。校验文件只检查完整性，不能证明来源。检测通过后会切换到新环境，旧环境保留。\n{path}",
                $"Import runs Python and scripts from this archive. A checksum verifies integrity only. The new environment is selected after verification. Existing environments are kept.\n{path}"),
                T("信任并导入", "Trust and import"))) return;
        }
        var service = new EnvironmentService(settings.Root);
        await DoAsync(Activity.Verify, async ct =>
        {
            setupOutput.Clear();
            var stage = create ? T("正在制作离线包", "Packing environment") : T("正在导入离线包", "Importing environment");
            StatusLine.Text = stage;
            ShowEnvironmentProgress(stage);
            void Report(string line)
            {
                var match = System.Text.RegularExpressions.Regex.Match(line, @"(\d+)% Completed");
                if (match.Success && int.TryParse(match.Groups[1].Value, out int percent))
                    Dispatcher.InvokeAsync(() => { if (operation?.Token == ct) ShowEnvironmentProgress(stage, percent); });
                else LogDeploy(line);
            }
            if (create)
            {
                var archive = await Task.Run(() => service.PackAsync(source!, path, Report, ct), ct);
                StatusLine.Text = T("离线包已生成", "Offline package ready");
                LogDeploy(archive);
                MessageDialog.ShowNotice(this,T("离线包已生成","Offline package ready"),
                    T($"请同时复制 ZIP 和同名 .sha256 文件。\n{archive}",$"Copy the ZIP and its .sha256 file together.\n{archive}"));
            }
            else
            {
                var result = await Task.Run(() => service.UnpackAsync(path, Report, ct), ct);
                ReleaseGesture();
                environment = result;
                settings.ExistingPython = result.PythonExecutable;
                environmentIssue = null;
                cudaAvailable = false;
                SaveSettings();
                RememberCheck(service);
                StatusLine.Text = result.Description;
                if (result.Checks?.Failed(CurrentDevice) == true)
                    MessageDialog.ShowNotice(this, T("已导入，部分模型未通过检测", "Imported with model check failures"),
                        result.Checks.Report(result.Device), warning: true);
                else ShowSuccess(T("已导入并切换环境", "Environment imported and selected"));
            }
        });
    }
}
