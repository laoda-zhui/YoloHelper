using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using YoloStudio.Annotation;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow : Window
{
    private enum Activity { None, LoadWorkspace, Cloud, Weights, Deploy, Verify, Export, Train, Predict, AutoAnnotation, ExportOnnx, LivePredict, CameraPredict, DeleteProject, DeleteTrainingRun, ImportDataset }

    private readonly StudioSettings settings = StudioSettings.Load();
    private readonly AnnotationView annotation = new();
    private readonly DispatcherTimer successToastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private IReadOnlyList<AnnotationProject> projects = [];
    private AnnotationProject? project;
    private EnvironmentStatus? environment;
    private EnvironmentIssue? environmentIssue;
    private bool cudaAvailable;
    private IReadOnlyList<TrainingRun> trainingRuns = [];
    private ScreenshotHotkey? hotkey;
    private ScreenshotModesDialog? screenshotDialog;
    private bool regionHotkeyRegistered;
    private bool fullScreenHotkeyRegistered;
    private CancellationTokenSource? operation;
    private Activity activity;
    private CancellationTokenSource? predictionOperation;
    private Activity predictionActivity;
    private bool predictionUsesGpu;
    private string? modelPath;
    private string? picturePath;
    private Prediction? currentResult;
    private string? resultPath;
    private void ResetPreview()
    {
        resultPath = null;
        currentResult = null;
        mediaPreview = null;
    }
    private bool ready;
    private bool synchronizing;
    private bool capturing;
    private bool trainingReportOpen;
    private bool closeAfterOperation;

    public MainWindow()
    {
        InitializeComponent();
        setupOutput = new(DeployLog);
        trainingOutput = new(TrainLog);
        InitializeModelChoices();
        InitializePredictionOptions();
        ShareUpdates.IsChecked = settings.ShareUpdateSuccess == true;
        ThemeChoice.SelectedIndex = Math.Clamp(settings.Theme, 0, 2);
        ThemeChoice.SelectionChanged += (_, _) =>
        {
            if (ThemeChoice.SelectedIndex < 0) return;
            settings.Theme = ThemeChoice.SelectedIndex;
            ((App)Application.Current).ApplyTheme(settings.Theme);
            SaveSettings();
        };
        successToastTimer.Tick += (_, _) => HideSuccess();
        SettingsMenu.Tag = T($"当前版本 v{UpdateService.CurrentVersion}", $"Installed version v{UpdateService.CurrentVersion}");
        SettingsVersion.Text = $"v{UpdateService.CurrentVersion}";
        DownloadMenuHost.Text = new Uri(UpdateService.UpdateWebsite).Host;
        DeployDownloadTitle.Text = T($"下载中心 · {DownloadMenuHost.Text}", $"Download center · {DownloadMenuHost.Text}");
        DownloadsMenuItem.ToolTip = UpdateService.UpdateWebsite;
        DownloadCenterUrl.Text = UpdateService.UpdateWebsite;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        AnnotationHost.Content = annotation;
        annotation.RecheckRequested += async () =>
        {
            if (!QualityButton.IsEnabled || project is not { } selected) return;
            if (CheckDataset(selected, TrainButton.IsEnabled, recheck: true))
            {
                Navigate("train");
                await StartCheckedTrainingAsync(true);
            }
        };
        annotation.CurrentImageChanged += (_, _) => RefreshAutoAnnotationButton();
        annotation.AutoRegionSelected += (name, region) => _ = RunAutoAnnotationAsync(null, null, 0, new AutoAnnotationRegion(name, region));
        annotation.AutoStrokeSelected += (name, points) => _ = RunAutoAnnotationAsync(null, null, 0, stroke: new AutoAnnotationStroke(name, points));
        ModelSize.ItemsSource = new[] { "n", "s", "m", "l", "x" };
        ModelSize.SelectedIndex = 0;
        foreach (var field in new[] { Epochs, Batch, ImageSize }) field.LostFocus += SaveTraining;
        ModelSize.SelectionChanged += SaveTraining;
        ModelFamily.SelectionChanged += SaveTraining;
        ModelFamily.SelectionChanged += ModelSize_Changed;
        CpuCheck.IsChecked = settings.ForceCpu;
        SourceInitialized += (_, _) =>
        {
            hotkey = new ScreenshotHotkey(this, CaptureScreenshot);
            regionHotkeyRegistered = hotkey.TryRegister(ScreenshotMode.Region, settings.Screenshot);
            fullScreenHotkeyRegistered = hotkey.TryRegister(ScreenshotMode.FullScreen, settings.FullScreenScreenshot);
            SetHotkeyDisplay();
        };
        Loaded += InitializeAsync;
        Closing += OnClosing;
        Activated += (_, _) => ScheduleUpdatePrompt();
        Closed += (_, _) =>
        {
            windowClosed = true;
            ReleaseImageSession();
            ReleaseGesture();
            successToastTimer.Stop();
            updateCheck?.Cancel();
            cameraRefresh?.Cancel();
        };
        Navigate("deploy");
    }

    private async void InitializeAsync(object sender, RoutedEventArgs e)
    {
        if (ready) return;
        ready = true;
        RestoreCloud();
        if (!StudioSettings.TryPrepare(settings.Root, out _)) settings.Root = StudioSettings.DefaultRoot();
        RootPath.Text = settings.Root;
        if (!await LoadWorkspaceAsync(settings.Root)) return;
        if (windowClosed || closeAfterOperation) return;
        var workspace = settings.Root;
        int days = settings.Days(workspace);
        if (days > 0 && workspace.Length > 0)
        {
            try
            {
                var removed = await Task.Run(() => PredictionHistory.Expire(workspace, days));
                if (removed > 0 && !windowClosed)
                    ShowSuccess(T($"已清理 {removed} 组过期识别结果", $"Removed {removed} expired prediction sets"));
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Prediction cleanup: {0}", ex.Message); }
            if (windowClosed) return;
        }
        if (!App.SuppressAutomaticUpdateCheck) _ = CheckForUpdatesAsync(manual: false);
        if (settings.Root.Length > 0 && !IsBusy && environment == null)
            await RestoreOrCheckEnvironmentAsync();
        if (!windowClosed && !settings.Welcomed && !IsBusy)
        {
            settings.Welcomed = true;
            SaveSettings();
            Welcome_Click(this, new());
        }
    }

    private async Task<bool> LoadWorkspaceAsync(string root, bool remember = false)
    {
        bool loaded = false;
        await DoAsync(Activity.LoadWorkspace, async ct =>
        {
            var store = new ProjectStore(root);
            // Only publish the snapshot after both scans complete. No WPF
            // collections or live projects are touched by the reader.
            var (items, runs) = await Task.Run(() =>
            {
                IReadOnlyList<AnnotationProject> items = root.Length == 0 ? [] : store.LoadProjects(ct);
                IReadOnlyList<TrainingRun> runs = root.Length == 0 ? [] : YoloRunner.GetHistory(root, items, ct);
                return (items, runs);
            }, ct);
            ct.ThrowIfCancellationRequested();
            settings.Root = root;
            if (remember) SaveSettings();
            ApplyWorkspace(items, runs);
            StatusLine.Text = "";
            if (store.LoadErrors.Count > 0)
            {
                var warning = T($"有 {store.LoadErrors.Count} 个项目文件未能读取。\n{store.LoadErrors[0]}",
                    $"Could not read {store.LoadErrors.Count} project file(s).\n{store.LoadErrors[0]}");
                StatusLine.Text = warning;
                LogDeploy(warning);
            }
            loaded = true;
        });
        return loaded;
    }

    private void ApplyWorkspace(IReadOnlyList<AnnotationProject> items, IReadOnlyList<TrainingRun> runs)
    {
        RootPath.Text = settings.Root;
        lastCheckUtc = null;
        environmentIssue = null;
        cudaAvailable = false;
        environment = null;
        ReleaseGesture();
        ResetPreview();
        picturePath = null;
        ClearModel();
        PredictionImage.Source = null;
        NoPrediction.Visibility = Visibility.Visible;
        PredictDetails.Text = "";
        setupOutput.Clear();
        DeployProgressPanel.Visibility = Visibility.Collapsed;
        trainingOutput.Clear();
        TrainProgress.Value = 0;
        TrainDetails.Text = "";
        annotation.ClearImageRemovalHistory();
        projects = items;
        trainingRuns = runs;
        BindProjects(items.FirstOrDefault());
        BindHistory(null, true);
    }

    private void Navigation_SizeChanged(object sender, SizeChangedEventArgs e) =>
        NavLogo.Visibility = e.NewSize.Height < 490 ? Visibility.Collapsed : Visibility.Visible;

    private void WorkspacePage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Reserve a readable log or preview even at 1366×768 with 150% DPI.
        // Only the configuration area scrolls. Its height never drives the page size.
        if (!e.HeightChanged) return;
        FrameworkElement settingsPanel = sender == DeployPage ? DeploySetupScroll :
            sender == TrainPage ? TrainingCard : PredictionSetupScroll;
        double reserve = sender == DeployPage ? 146 : sender == TrainPage ? 128 : 114;
        settingsPanel.MaxHeight = Math.Max(100, e.NewSize.Height - reserve);
    }

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var changed = string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetItemStatus(button));
        Navigate((string)button.Tag);
        if (changed && SystemParameters.ClientAreaAnimation)
            PageFrame.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.72, 1,
                TimeSpan.FromMilliseconds(160)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
    }

    private void Navigate(string page)
    {
        if (page != "predict")
        {
            CloseCameraPanel();
            if (predictionOperation == null) ReleaseImageSession();
        }
        var workbench = page == "label";
        if (workbench && LabelPage.Visibility == Visibility.Collapsed && predictionOperation is null &&
            activity is (Activity.None or Activity.Verify))
            StatusLine.Text = "";
        PageHeading.Visibility = workbench || page == "settings" ? Visibility.Collapsed : Visibility.Visible;
        HeaderProject.Visibility = page == "train" ? Visibility.Visible : Visibility.Collapsed;
        DeployDownloads.Visibility = DeployPage.Visibility = page == "deploy" ? Visibility.Visible : Visibility.Collapsed;
        ProjectsPage.Visibility = page == "projects" ? Visibility.Visible : Visibility.Collapsed;
        LabelPage.Visibility = workbench ? Visibility.Visible : Visibility.Collapsed;
        TrainPage.Visibility = page == "train" ? Visibility.Visible : Visibility.Collapsed;
        PredictPage.Visibility = page == "predict" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "train") RefreshTrainingRecommendation();
        if (page == "projects") RefreshProjectManagement();
        foreach (var button in new[] { DeployNav, ProjectsNav, LabelNav, TrainNav, PredictNav, SettingsButton })
        {
            var selected = (string)button.Tag == page;
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected ? T("当前页面", "Current page") : "");
            if (selected) PageTitle.Text = System.Windows.Automation.AutomationProperties.GetName(button);
        }
    }

    private async void ChooseDirectory_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = T("选择可写的英文目录，例如 C:\\YoloHelper", "Choose a writable ASCII path, such as C:\\YoloHelper") };
        if (Directory.Exists(settings.Root)) picker.InitialDirectory = settings.Root;
        if (picker.ShowDialog(this) != true) return;
        if (await TryChangeWorkspaceAsync(picker.FolderName) && !windowClosed && !closeAfterOperation)
            await VerifyAsync();
    }

    private async Task<bool> TryChangeWorkspaceAsync(string directory)
    {
        if (IsBusy || importing) return false;
        if (annotation.HasPendingProjectWork && !MessageDialog.Confirm(this, T("更换工作目录", "Change workspace"),
            T("还有未完成的标注或未审核的候选。要放弃并更换工作目录吗？",
                "You have unfinished annotations or pending suggestions. Discard them and change workspace?"),
            T("放弃并更换", "Discard and change"))) return false;
        if (!StudioSettings.TryPrepare(directory, out var error)) { ShowError(error); return false; }
        return await LoadWorkspaceAsync(directory, remember: true);
    }

    private void CpuCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        settings.ForceCpu = CpuCheck.IsChecked == true;
        SaveSettings();
        RefreshControls();
    }

    private string CurrentDevice => settings.ForceCpu ? "cpu" : environment?.Device ?? "cpu";
    private string PredictionDevice => activity == Activity.Train || string.Equals(Path.GetExtension(modelPath), ".onnx", StringComparison.OrdinalIgnoreCase) ? "cpu" : CurrentDevice;
    private bool IsBusy => operation is not null || predictionOperation is not null;
    private bool CanStartPrediction => !closeAfterOperation && predictionOperation is null &&
        (operation is null || activity == Activity.Train);
    private bool GpuPredictionBlocksTraining => predictionOperation is not null && predictionUsesGpu && CurrentDevice != "cpu";
    private bool CanStartTraining => !closeAfterOperation && operation is null && !GpuPredictionBlocksTraining;

    private async Task VerifyAsync(bool showResult = false, string? candidate = null)
    {
        var service = new EnvironmentService(settings.Root);
        EnvironmentStatus? result = null;
        var completed = false;
        await DoAsync(Activity.Verify, async ct =>
        {
            var selectedPath = candidate ?? settings.ExistingPython;
            result = await service.VerifyAsync(LogDeploy, ct, selectedPath, searchRegistered: showResult);
            bool gpu = result?.Device == "cpu" && await service.CanEnableCudaAsync(LogDeploy, ct);
            if (result?.Device == "cpu") result = result with { DriverAdvice = service.DriverAdvice };
            ct.ThrowIfCancellationRequested();
            // A failed manual selection must not invalidate the current working interpreter.
            bool applyResult = result is not null || candidate is null || environment is null;
            if (applyResult)
            {
                if (preparedGestureModel?.Environment != result) ReleaseGesture();
                environment = result;
                environmentIssue = result is null ? service.Issue : null;
                cudaAvailable = gpu;
            }
            if (result is { } selected && (candidate is not null || showResult && selectedPath is null && !selected.IsManaged))
            {
                settings.ExistingPython = selected.IsManaged ? null : selected.PythonExecutable;
                SaveSettings();
            }
            if (applyResult) RememberCheck(service);
            if (showResult)
                LogDeploy(result?.Checks?.Failed(CurrentDevice) == true ? T("请查看未通过的模型和设备。", "Review failed model and device checks.")
                    : result is { } detected ? T($"环境检测通过。{detected.Description}", $"Environment check passed. {detected.Description}")
                    : service.Issue?.Title ?? T("未找到兼容的 YOLO 环境。", "No compatible YOLO environment was found."));
            StatusLine.Text = "";
            completed = true;
        }, showError: showResult);

        if (!showResult || !completed || closeAfterOperation) return;
        if (result is null && service.Issue is { } issue)
        {
            if (ConfirmSetup(service, issue)) await InstallEnvironmentAsync(service);
            return;
        }
        var message = result is { } installed
            ? $"{DeployStateTitle.Text}\n\n{DeployDetails.Text}\n\n{installed.Checks?.Report(installed.Device)}\n\n{installed.PythonExecutable}"
            : T("未找到兼容环境。可在「查找已有环境」中手动选择 python.exe，或点击「一键部署环境」。",
                "No compatible environment found. Choose python.exe under Find existing environment or select Install environment.");
        MessageDialog.ShowNotice(this, T("环境检测", "Check environment"), message, warning: result?.Checks?.Failed(CurrentDevice) != false);
    }

    private bool ConfirmSetup(EnvironmentService service, EnvironmentIssue? issue)
    {
        var action = issue?.Action ?? DeployButton.Content.ToString()!;
        var details = issue is null ? DeployDetails.Text : $"{issue.Details}\n{issue.Python}";
        var target = service.ManagedPrefix;
        var plan = T($"内置环境使用 Python 3.11、Ultralytics 8.4.230，按显卡匹配 PyTorch。可能需要联网下载，已有内置组件可能被替换。\n{target}\n\n外部环境、项目和模型保持不变。验证通过后切换到内置环境。",
            $"Set up Python 3.11, Ultralytics 8.4.230 and matching PyTorch. Managed packages may be downloaded or replaced.\n{target}\n\nExternal environments, projects and models are preserved. Switch after verification.");
        return MessageDialog.Confirm(this, issue?.Title ?? action, $"{details}\n\n{plan}", action);
    }

    private async void Verify_Click(object sender, RoutedEventArgs e) => await VerifyAsync(showResult: true);

    private async void UseExisting_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<ExistingEnvironmentCandidate>? candidates = null;
        await DoAsync(Activity.Verify, async ct =>
        {
            candidates = await new EnvironmentService(settings.Root).DiscoverExistingAsync(LogDeploy, ct);
        });
        if (candidates is null || closeAfterOperation) return;

        var picker = new ExistingEnvironmentDialog(candidates) { Owner = this };
        if (picker.ShowDialog() != true) return;
        if (picker.PythonExecutable is { } python) await VerifyAsync(showResult: true, candidate: python);
        else await ChooseExistingPythonAsync();
    }

    private async Task ChooseExistingPythonAsync()
    {
        var picker = new OpenFileDialog { Title = T("选择已有 YOLO 环境中的 python.exe", "Select python.exe from an existing YOLO environment"), Filter = "Python (python.exe)|python.exe", FileName = "python.exe" };
        if (Path.GetDirectoryName(settings.ExistingPython ?? environment?.PythonExecutable ?? "") is { } directory && Directory.Exists(directory))
            picker.InitialDirectory = directory;
        if (picker.ShowDialog(this) == true) await VerifyAsync(showResult: true, candidate: picker.FileName);
    }

    private async void ClearExisting_Click(object sender, RoutedEventArgs e)
    {
        settings.ExistingPython = null;
        SaveSettings();
        await VerifyAsync();
    }

    private void OpenWheelFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(settings.Root, "downloads", "wheels")).FullName;
            using var explorer = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private async void Deploy_Click(object sender, RoutedEventArgs e)
    {
        var service = new EnvironmentService(settings.Root);
        if ((environmentIssue is not null || environment is not null) && !ConfirmSetup(service, environmentIssue)) return;
        await InstallEnvironmentAsync(service);
    }

    private async Task InstallEnvironmentAsync(EnvironmentService service)
    {
        setupOutput.Clear();
        await DoAsync(Activity.Deploy, async ct =>
        {
            ReleaseGesture();
            var progress = new Progress<DeploymentProgress>(step =>
            {
                if (operation?.Token == ct && !ct.IsCancellationRequested)
                    ShowEnvironmentProgress(step.Stage, step.Percent, step.DownloadPercent);
            });
            if (environment?.IsManaged == true)
            {
                environment = null;
                RememberCheck(service);
            }
            try
            {
                var deployed = await service.DeployAsync(LogDeploy, ct, progress);
                ct.ThrowIfCancellationRequested();
                var target = settings.ForceCpu ? "cpu" : deployed.Device;
                if (environment is { IsManaged: false } && deployed.Checks?.Failed(target) == true)
                    throw new InvalidOperationException(T("内置环境的模型检测未全部通过，已保留原环境。请查看部署日志。",
                        "Some managed model checks failed. The original interpreter is still selected. See the setup log."));
                environment = deployed;
            }
            catch
            {
                if (environment is null)
                    environmentIssue = new(Path.Combine(service.ManagedPrefix, "python.exe"), true,
                        T("部署未完成", "Setup incomplete"), T("查看日志后重试，可复用已完成的步骤。", "Check the log and retry to reuse completed steps."));
                throw;
            }
            environmentIssue = null;
            cudaAvailable = environment.CudaFallback;
            ShowEnvironmentProgress(environment.Checks?.Failed(CurrentDevice) == true
                ? T("已安装，部分模型未通过检测", "Installed with model check failures")
                : T("部署完成", "Installation complete"), 100);
            if (settings.ExistingPython is not null)
            {
                settings.ExistingPython = null;
                SaveSettings();
            }
            RememberCheck(service);
        });
    }

    private void BindProjects(AnnotationProject? selected)
    {
        synchronizing = true;
        LabelProjects.ItemsSource = projects;
        TrainProjects.ItemsSource = projects;
        ProjectManagerList.ItemsSource = projects;
        synchronizing = false;
        SelectProject(selected, rebindModels: true);
    }

    private void SelectProject(AnnotationProject? selected, bool rebindModels = false)
    {
        bool managerSelectionChanged = !ReferenceEquals(ProjectManagerList.SelectedItem, selected);
        synchronizing = true;
        LabelProjects.SelectedItem = selected;
        TrainProjects.SelectedItem = selected;
        ProjectManagerList.SelectedItem = selected;
        synchronizing = false;
        if (!ReferenceEquals(project, selected))
        {
            if (activity != Activity.Train && !WatchingCloud) ResetTrainingView();
            project = selected;
            RestoreTraining();
            annotation.SetProject(project);
        }
        NoProject.Visibility = project is null ? Visibility.Visible : Visibility.Collapsed;
        AnnotationHost.Visibility = project is null ? Visibility.Collapsed : Visibility.Visible;
        HeaderProject.Text = project is null ? "" : $"{project.Name} · {TrainingRun.TaskName(project.Task)}";
        if (managerSelectionChanged || rebindModels) RefreshProjectModels();
        RefreshControls();
    }

    private void ProjectChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || synchronizing || sender is not ComboBox box) return;
        var next = box.SelectedItem as AnnotationProject;
        if (ReferenceEquals(project, next)) return;
        if (!ConfirmProjectSwitch())
        {
            // The selector has already changed, but the annotation view still owns the draft.
            synchronizing = true;
            try { box.SelectedItem = project; }
            finally { synchronizing = false; }
            return;
        }
        SelectProject(next);
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || settings.Root.Length == 0 || !ConfirmProjectSwitch()) return;
        var dialog = new ProjectDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var created = new ProjectStore(settings.Root).Create(dialog.ProjectName, dialog.Task, dialog.Keypoints);
            projects = projects.Append(created).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            BindProjects(created);
            RefreshHistory();
            StatusLine.Text = T("项目已创建。可以添加图片、文件夹或截图。", "Project created. Add images, folders, or screenshots.");
            ShowSuccess(T("项目已创建", "Project created"));
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (project is not { } selected) return;
        var picker = new OpenFolderDialog { Title = T("选择数据集导出的上级目录", "Choose the parent folder for the exported dataset") };
        if (picker.ShowDialog(this) != true) return;
        var path = Path.Combine(picker.FolderName, $"yolo-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
        await DoAsync(Activity.Export, async ct =>
        {
            var dataset = await Task.Run(() => DatasetExporter.Export(selected, path, ct), ct);
            StatusLine.Text = T($"已导出训练集 {dataset.TrainCount} 张，验证集 {dataset.ValidationCount} 张。目录为 {path}", $"Exported {dataset.TrainCount} training images and {dataset.ValidationCount} validation images to {path}");
            ShowSuccess(T("数据集导出成功", "Dataset exported"));
        });
    }

    private void SetHotkeyDisplay()
    {
        var full = $"{T("快速全屏截图", "Full-screen capture")}  {settings.FullScreenScreenshot.Display}{(fullScreenHotkeyRegistered ? "" : T("（未注册）", " (unavailable)"))}";
        var region = $"{T("指定区域截图", "Region capture")}  {settings.Screenshot.Display}{(regionHotkeyRegistered ? "" : T("（未注册）", " (unavailable)"))}";
        FullScreenItem.InputGestureText = fullScreenHotkeyRegistered ? settings.FullScreenScreenshot.Display : T("未注册", "Unavailable");
        RegionItem.InputGestureText = regionHotkeyRegistered ? settings.Screenshot.Display : T("未注册", "Unavailable");
        HotkeyButton.ToolTip = T($"{full}\n{region}\n单击更改截图热键。", $"{full}\n{region}\nClick to change the capture shortcuts.");
    }

    private void Hotkey_Click(object sender, RoutedEventArgs e)
    {
        if (predictionActivity == Activity.LivePredict || capturing || screenshotDialog is not null) return;
        screenshotDialog = new ScreenshotModesDialog(settings.Screenshot, settings.FullScreenScreenshot,
            RegisterScreenshotHotkey, regionHotkeyRegistered, fullScreenHotkeyRegistered) { Owner = this };
        try { screenshotDialog.ShowDialog(); }
        finally
        {
            screenshotDialog = null;
            ScheduleUpdatePrompt();
        }
    }

    private bool RegisterScreenshotHotkey(ScreenshotMode mode, HotkeyBinding binding)
    {
        if (hotkey?.TryRegister(mode, binding) != true) return false;
        if (mode == ScreenshotMode.FullScreen)
        {
            settings.FullScreenScreenshot = binding;
            fullScreenHotkeyRegistered = true;
        }
        else
        {
            settings.Screenshot = binding;
            regionHotkeyRegistered = true;
        }
        SaveSettings();
        SetHotkeyDisplay();
        return true;
    }

    private void Screenshot_Click(object sender, RoutedEventArgs e)
    {
        if (ScreenshotButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = ScreenshotButton;
        menu.IsOpen = true;
    }

    private async void ScreenshotMode_Click(object sender, RoutedEventArgs e)
    {
        var mode = (string)((MenuItem)sender).Tag == "FullScreen" ? ScreenshotMode.FullScreen : ScreenshotMode.Region;
        if (ScreenshotButton.ContextMenu is { } menu) menu.IsOpen = false;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        CaptureScreenshot(mode);
    }

    private void CaptureScreenshot(ScreenshotMode mode)
    {
        var dialog = screenshotDialog;
        if (windowClosed || closeAfterOperation || capturing || updateDialogOpen ||
            !ScreenshotHotkey.CanReceiveCapture((Window?)dialog ?? this)) return;
        if (dialog is not null && (!dialog.IsVisible || !LabelPage.IsVisible)) return;
        if (predictionActivity == Activity.LivePredict ||
            activity is Activity.LoadWorkspace or Activity.Train or Activity.Export or Activity.AutoAnnotation or Activity.DeleteProject or Activity.DeleteTrainingRun or Activity.ImportDataset)
        {
            dialog?.SetCaptureStatus(T("请等当前任务结束后再截图。", "Wait for the current task to finish before capturing."));
            return;
        }
        if (project is null)
        {
            var message = T("请先新建或选择一个标注项目。", "Create or select an annotation project first.");
            if (dialog is not null) dialog.SetCaptureStatus(message);
            else
            {
                Navigate("label");
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                StatusLine.Text = message;
            }
            return;
        }
        if (dialog is not null && annotation.HasUnfinishedWork)
        {
            dialog.SetCaptureStatus(T("请先完成或取消当前标注。", "Finish or cancel the current annotation first."));
            return;
        }
        capturing = true;
        string? path = null;
        try
        {
            var fullScreen = mode == ScreenshotMode.FullScreen;
            var image = fullScreen ? RegionCapture.CaptureFullScreen() : RegionCapture.Select();
            if (image is null)
            {
                dialog?.SetCaptureStatus(T("已取消区域截图。", "Region capture cancelled."));
                return;
            }
            var directory = Path.Combine(settings.Root, "temp");
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, $"{(fullScreen ? "screen" : "region")}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}.png");
            ProjectImageFile.WritePng(image, path);
            if (dialog is null)
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                Navigate("label");
            }
            if (annotation.ImportFiles([path]) > 0)
            {
                StatusLine.Text = fullScreen ? T("全屏截图已加入当前项目。", "Full-screen capture added to the current project.")
                    : T("区域截图已加入当前项目。", "Region capture added to the current project.");
                dialog?.SetCaptureStatus(StatusLine.Text);
            }
            else dialog?.SetCaptureStatus(T("未添加截图，请查看标注页提示。", "No image added. See the annotation page for details."));
        }
        catch (Exception error)
        {
            if (dialog is null) ShowError(error.Message);
            else MessageDialog.ShowNotice(dialog, "YoloHelper", error.Message, warning: true);
        }
        finally
        {
            if (path is not null)
            {
                try { File.Delete(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            capturing = false;
            ScheduleUpdatePrompt();
        }
    }

    private void ModelSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ModelHint is null) return;
        RefreshWeightChoice();
        ModelHint.Text = (ModelSize.SelectedItem as string) switch
        {
            "s" => T("轻量应用。在训练速度和模型容量之间取平衡。", "For lightweight applications. Balances training speed and model capacity."),
            "m" => T("适合有独立显卡的常规训练，建议先确认显存是否够用。", "For general training on a dedicated GPU. Check available GPU memory first."),
            "l" => T("适合显存较充裕时做效果对照，训练时间更长。", "For accuracy comparisons with more GPU memory and longer training times."),
            "x" => T("这一系列中容量最大，适合显存和训练时间充足时使用。", "The largest model in the series. Use it when GPU memory and training time are available."),
            _ => T("最小模型。适合快速验证、CPU 和第一次训练。", "The smallest model. Use it for a quick check, CPU training, or a first run.")
        };
        RefreshTrainingRecommendation();
    }

    private void RefreshTrainingRecommendation()
    {
        if (TrainingRecommendation is null || TrainPage.Visibility != Visibility.Visible) return;
        if (initialWeight != null)
        {
            TrainingRecommendation.Text = T("将沿用初始权重的模型结构，新建独立训练记录。","Uses the selected model architecture and creates a separate run.");
            return;
        }
        if (project is not { } selected || ModelSize.SelectedItem is not string variant)
        {
            TrainingRecommendation.Text = T("选择项目后查看训练参数建议。", "Choose a project to see suggested settings.");
            return;
        }

        int positives = 0;
        int negatives = 0;
        foreach (var image in selected.Images)
        {
            if (image.IsNegative) negatives++;
            else if (image.Annotations.Count > 0) positives++;
        }
        int prepared = positives + negatives;
        int pending = selected.Images.Count - prepared;
        if (positives < 2)
        {
            TrainingRecommendation.Text = T($"至少标注 2 张含目标的图片后查看建议。当前 {positives} 张含目标，{pending} 张待标注。",
                $"Label at least 2 images with objects for a recommendation ({positives} labeled, {pending} pending).");
            return;
        }

        bool cpu = !IsCloud && CurrentDevice == "cpu";
        var (imageSize, maxBatch, epochReduction) = (variant, cpu) switch
        {
            ("s", false) => (640, 4, 0),
            ("m", false) => (640, 4, 5),
            ("l", false) => (512, 2, 10),
            ("x", false) => (512, 1, 10),
            ("s", true) => (416, 2, 0),
            ("m", true) => (384, 1, 5),
            ("l" or "x", true) => (320, 1, 10),
            (_, true) => (416, 4, 0),
            _ => (640, 8, 0)
        };
        int epochs = (prepared < 50 ? 30 : prepared < 500 ? 50 : 70) - epochReduction;
        int estimatedTrainCount = prepared - DatasetExporter.TargetValidationCount(prepared);
        int batch = new[] { 8, 4, 2, 1 }.First(value => value <= Math.Min(maxBatch, estimatedTrainCount));
        string device = IsCloud ? T("远程 GPU","Cloud GPU") : cpu ? "CPU" : "CUDA";
        TrainingRecommendation.Text = T(
            $"起步建议 · {prepared} 张就绪 · {device} · {ModelFamily.SelectedItem}{variant}   {epochs} 轮 / {imageSize} px / 批量 {batch}",
            $"Starting point · {prepared} images ready · {device} · {ModelFamily.SelectedItem}{variant}   {epochs} epochs / {imageSize} px / batch {batch}");
    }

    private AugmentationProfile CurrentAugmentation => config.Augmentation;

    private void Augmentation_Click(object sender, RoutedEventArgs e)
    {
        if (project is not { } selected) return;
        bool customPose = selected.Task == YoloTask.Pose && !selected.KeypointNames.SequenceEqual(ProjectStore.CocoKeypointNames);
        var dialog = new AugmentationDialog(CurrentAugmentation, customPose, selected, (Style)TrainPage.FindResource("TrainingHelp")) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        config = config with { Profile = Array.IndexOf(AugmentationDialog.Names,dialog.Result.Name), Values = dialog.Result.Options };
        SaveTraining();
        RefreshControls();
    }

    private void Quality_Click(object sender, RoutedEventArgs e)
    {
        if (project is { } selected) CheckDataset(selected, false);
    }

    private bool CheckDataset(AnnotationProject selected, bool training, bool recheck = false)
    {
        capturing = true;
        try
        {
            var dialog = new DatasetQualityDialog(selected, training, recheck) { Owner = this };
            bool accepted = dialog.ShowDialog() == true;
            if (windowClosed || selected != project) return false;
            if (dialog.Result is { } report)
            {
                if (dialog.Target != null) Navigate("label");
                annotation.SetFindings(report, dialog.SelectedIssue, dialog.Target,
                    !accepted && (dialog.Target != null || annotation.ReviewActive));
            }
            return accepted;
        }
        finally { capturing = false; }
    }

    private async void Train_Click(object sender, RoutedEventArgs e) => await StartCheckedTrainingAsync(false);

    private async Task StartCheckedTrainingAsync(bool alreadyChecked, bool uploadOnly=false)
    {
        if (project is not { } selected || !(IsCloud ? CanSubmitCloud : CanStartTraining && environment != null)) return;
        var installed = environment;
        if (!int.TryParse(Epochs.Text, out var epochs) || epochs < 1 ||
            !int.TryParse(ImageSize.Text, out var size) || size < 32 || size % 32 != 0 ||
            !int.TryParse(Batch.Text, out var batch) || batch < 1)
        {
            ShowError(T("轮数和批量大小须为正整数，图片尺寸须为 32 的正整数倍。", "Epochs and batch size must be positive integers. Image size must be a positive multiple of 32."));
            return;
        }
        SaveTraining();
        var job = config with { Imported = initialWeight != null };
        if (IsCloud)
        {
            if (alreadyChecked || CheckDataset(selected,true))
                await SubmitCloud(selected,job,uploadOnly);
            return;
        }
        if (!CheckTrainingFamily(job)) return;
        if (!alreadyChecked && !CheckDataset(selected, true)) return;
        if (!job.Imported && !await PrepareSelectedAsync(true)) return;
        if (project == selected && environment == installed && !closeAfterOperation)
            await RunTrainingAsync(job, null);
    }

    private async Task RunTrainingAsync(TrainingConfig job, string? resume)
    {
        if (!CanStartTraining || project is not { } selected || environment is not { } installed) return;
        if (resume != null && !CheckTrainingFamily(job)) return;
        var device = CurrentDevice;
        var modelAtTrainingStart = modelPath;
        var epochs = job.Epochs;
        var augmentation = job.Augmentation;
        var action = completionAction;
        bool completed = false;
        trainingOutput.Clear();
        LogTrain(T($"数据增强 · {augmentation.Name}", $"Augmentation · {augmentation.Name}"));
        TrainProgress.Maximum = epochs;
        TrainProgress.Value = 0;
        TrainDetails.Text = T($"正在用 {DeviceName(device)} 准备数据集。", $"Preparing the dataset for {DeviceName(device)}.");
        await DoAsync(Activity.Train, async ct =>
        {
            StartTrainingMonitor(epochs);
            TrainSetupHeading.Text = $"{selected.Name} · " + (resume != null ? T("断点续训","Resuming") + " · " + (job.Imported ? T("导入权重","Imported") : job.Family + job.Size) :
                job.Imported ? T("增量训练","Fine-tuning") : $"{job.Family}{job.Size}");
            var run = await YoloRunner.TrainAsync(installed, device, selected, job, initialWeight, resume, LogTrain, (done, total, seconds, metrics) =>
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (operation?.Token != ct || ct.IsCancellationRequested) return;
                    TrainProgress.Value = Math.Min(done, total);
                    UpdateTrainingMonitor(done, seconds, metrics, selected.Task);
                    TrainDetails.Text = T($"{DeviceName(device)} · 已完成 {Math.Min(done, total)} / {total} 轮", $"{DeviceName(device)} · {Math.Min(done, total)} / {total} epochs complete");
                });
            }, ct);
            TrainDetails.Text = run.CompletedEpochs is int actual && actual < epochs
                ? T($"已提前停止 · 完成 {actual}/{epochs} 轮。", $"Stopped early · {actual}/{epochs} epochs completed.")
                : T("训练完成。点击「查看训练报告」可查看验证指标。", "Training complete. Select View training report to see validation metrics.");
            StatusLine.Text = T($"模型已保存至 {run.WeightPath}", $"Model saved to {run.WeightPath}");
            bool keepPredictionModel = predictionOperation is not null || capturing || PredictPage.Visibility == Visibility.Visible ||
                lastLiveOptions is not null || currentResult is not null ||
                !string.Equals(modelPath, modelAtTrainingStart, StringComparison.OrdinalIgnoreCase);
            RefreshHistory(keepPredictionModel ? modelPath : run.WeightPath, selectNewestIfMissing: !keepPredictionModel);
            if (!IsActive && !closeAfterOperation) (Application.Current as App)?.TrainingFinished(selected.Name);
            ShowSuccess(T("模型训练完成", "Model training complete"));
            completed = true;
        });
        completionAction = 0;
        RefreshAdvanced();
        FindInterrupted();
        if (completed) await ConfirmPowerAsync(action);
    }

    private static string DeviceName(string device) => device == "cpu" ? "CPU" : T($"CUDA 显卡 {device}", $"CUDA GPU {device}");

    private void RefreshHistory(string? selectPath = null, bool selectNewestIfMissing = true)
    {
        trainingRuns = settings.Root.Length == 0 ? [] : YoloRunner.GetHistory(settings.Root, projects);
        BindHistory(selectPath, selectNewestIfMissing);
        RefreshProjectModels(preserveSelection: true);
    }

    private void BindHistory(string? selectPath, bool selectNewestIfMissing)
    {
        synchronizing = true;
        History.ItemsSource = trainingRuns;
        History.SelectedItem = trainingRuns.FirstOrDefault(run => string.Equals(run.WeightPath, selectPath ?? modelPath, StringComparison.OrdinalIgnoreCase)) ??
            (modelPath is null && selectNewestIfMissing ? trainingRuns.FirstOrDefault() : null);
        synchronizing = false;
        if (History.SelectedItem is TrainingRun selected) SetModel(selected.WeightPath, selected.DisplayName);
        else if (modelPath is { } path && !File.Exists(path))
        {
            // A missing history or local file must not leave prediction actions enabled.
            // Keep any finished preview available for saving and let an active job finish.
            ClearModel(missing: true);
            RefreshControls();
        }
        else RefreshHistoryAvailability();
    }

    private void RefreshHistoryAvailability() => History.IsEnabled = CanStartPrediction && History.HasItems;

    private void ClearModel(bool missing = false)
    {
        modelPath = null;
        lastLiveOptions = null;
        if (predictionOperation is null) ReleaseImageSession();
        History.SelectedIndex = -1;
        ModelPathHint.ToolTip = null;
        ModelPathHint.Text = missing
            ? T("模型文件已移动，请重新选择。", "The model file has moved. Select it again.")
            : T("从训练历史选择模型，或选择本地 .pt 或 .onnx 文件。", "Choose a model from history or browse for a local .pt or .onnx file.");
    }

    private bool CheckPredictionModel(string path)
    {
        if (File.Exists(path)) return true;
        ClearModel(missing: true);
        RefreshControls();
        ShowError(ModelPathHint.Text);
        return false;
    }

    private void History_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || synchronizing) return;
        if (History.SelectedItem is TrainingRun run && CheckPredictionModel(run.WeightPath))
            SetModel(run.WeightPath, run.DisplayName, preload: true);
        else RefreshTrainingReportButtons();
    }

    private async void LatestTrainingReport_Click(object sender, RoutedEventArgs e)
    {
        if (RecentRun(project) is { } run) await ShowTrainingReportAsync(run);
    }

    private async void HistoryTrainingReport_Click(object sender, RoutedEventArgs e)
    {
        if (History.SelectedItem is TrainingRun run) await ShowTrainingReportAsync(run);
    }

    private async Task ShowTrainingReportAsync(TrainingRun run)
    {
        if (trainingReportOpen || IsBusy || capturing || updateDialogOpen) return;
        trainingReportOpen = true;
        RefreshTrainingReportButtons();
        try
        {
            var metrics = await Task.Run(() => TrainingMetrics.Load(run));
            if (windowClosed || IsBusy || capturing || screenshotDialog is not null || !IsEnabled) return;
            new TrainingReportDialog(run, metrics) { Owner = this }.ShowDialog();
        }
        catch (Exception error)
        {
            if (!windowClosed) ShowError(error.Message, T("训练报告", "Training report"));
        }
        finally
        {
            trainingReportOpen = false;
            if (!windowClosed)
            {
                RefreshTrainingReportButtons();
                ScheduleUpdatePrompt();
            }
        }
    }

    private void RefreshTrainingReportButtons()
    {
        var canShow = !IsBusy && !trainingReportOpen;
        LatestTrainingReportButton.IsEnabled = canShow && RecentRun(project) is not null;
        HistoryActions.IsEnabled = HistoryTrainingReportButton.IsEnabled = canShow && History.SelectedItem is TrainingRun;
        DeleteHistoryRunButton.IsEnabled = canShow && History.SelectedItem is TrainingRun;
        bool hasProjectModel = ProjectModelsList.SelectedItem is TrainingRun;
        ProjectModelReportButton.IsEnabled = DeleteProjectModelButton.IsEnabled = canShow && hasProjectModel;
        UseProjectModelButton.IsEnabled = CanStartPrediction && hasProjectModel;
        OpenProjectModelFolderButton.IsEnabled = !IsBusy && hasProjectModel;
    }

    private void OpenLastRun_Click(object sender, RoutedEventArgs e)
    {
        if (RecentRun(project) is { } run) OpenInWindows(run.OutputDirectory);
    }

    private void PredictionMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void ModelFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = T("选择 Ultralytics 模型", "Choose an Ultralytics model"), Filter = "Ultralytics (*.pt;*.onnx)|*.pt;*.onnx" };
        if (picker.ShowDialog(this) != true) return;
        History.SelectedIndex = -1;
        SetModel(picker.FileName, picker.FileName, preload: true);
    }

    private void SetModel(string path, string caption, bool preload = false)
    {
        if (!string.Equals(modelPath, path, StringComparison.OrdinalIgnoreCase)) lastLiveOptions = null;
        if (modelPath != path && currentResult is not null)
        {
            ResetPreview();
            PredictionImage.Source = null;
            NoPrediction.Visibility = Visibility.Visible;
            if (picturePath is { } image)
            {
                try { PreviewPicture(image); }
                catch (Exception error) { picturePath = null; PredictDetails.Text = error.Message; }
            }
        }
        if (modelPath != path) ReleaseImageSession();
        modelPath = path;
        ModelPathHint.Text = caption + (Path.GetExtension(path).Equals(".onnx", StringComparison.OrdinalIgnoreCase)
            ? T(" · CPU · 首次使用可能需联网安装 ONNX Runtime", " · CPU · First use may download ONNX Runtime") : "");
        ModelPathHint.ToolTip = path;
        if (preload && PredictPage.IsVisible && !CameraPanel.IsVisible && CanStartPrediction &&
            environment is { } env && Path.GetExtension(path).Equals(".pt", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            PrepareImageSession(env, path, PredictionDevice);
        RefreshControls();
    }

    private YoloRunner.ImageSession? imageSession;

    private void ReleaseImageSession()
    {
        imageSession?.Dispose();
        imageSession = null;
    }

    private YoloRunner.ImageSession PrepareImageSession(EnvironmentStatus env, string path, string device)
    {
        if (imageSession?.Matches(env, path, device) != true)
        {
            ReleaseImageSession();
            imageSession = new(env, path, device);
        }
        return imageSession;
    }

    private void Picture_Click(object sender, RoutedEventArgs e)
    {
        if (CanStartPrediction && environment is { } env && modelPath is { } model &&
            Path.GetExtension(model).Equals(".pt", StringComparison.OrdinalIgnoreCase) && File.Exists(model))
            PrepareImageSession(env, model, PredictionDevice);
        var picker = new OpenFileDialog { Title = T("选择要识别的图片", "Choose an image for prediction"), Filter = T("图片 (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp", "Images (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp") };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            PreviewPicture(picker.FileName);
            picturePath = picker.FileName;
            ResetPreview();
            RefreshControls();
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private void PreviewPicture(string path)
    {
        using var input = File.OpenRead(path);
        PredictionImage.Source = ProjectImageFile.Decode(input);
        PredictDetails.Text = path;
        NoPrediction.Visibility = Visibility.Collapsed;
    }

    private async void Predict_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartPrediction || environment is not { } installed || modelPath is not { } model || picturePath is not { } image) return;
        if (!CheckPredictionModel(model)) return;
        if (!File.Exists(image))
        {
            picturePath = null;
            RefreshControls();
            ShowError(T("图片文件已移动，请重新选择。", "The image file has moved. Choose another image."));
            return;
        }
        ResetPreview();
        var device = PredictionDevice;
        PredictDetails.Text = T($"正在使用 {DeviceName(device)} 识别。", $"Running prediction on {DeviceName(device)}.");
        await DoAsync(Activity.Predict, async ct =>
        {
            var timer = Stopwatch.StartNew();
            var session = PrepareImageSession(installed, model, device);
            if (!session.Loaded) PredictDetails.Text = T("正在加载模型，后续图片将复用此模型…", "Loading the model for this and subsequent images…");
            PredictionBusy.Visibility = Visibility.Visible;
            Prediction prediction;
            try
            {
                var drawing = Drawing();
                try { prediction = await session.PredictAsync(image, drawing, ct); }
                catch (PythonSession.NativeCrashException) when (!ct.IsCancellationRequested &&
                    modelPath == model && picturePath == image && File.Exists(model) && File.Exists(image))
                {
                    // Only retry a read-only preview, once. Never repeat training,
                    // file exports, user cancellations or ordinary input errors.
                    ReleaseImageSession();
                    PredictDetails.Text = T("模型进程异常退出，正在重新加载并重试一次…",
                        "Model worker crashed. Reloading and retrying once…");
                    ct.ThrowIfCancellationRequested();
                    prediction = await PrepareImageSession(installed, model, device).PredictAsync(image, drawing, ct);
                }
            }
            catch { ReleaseImageSession(); throw; }
            finally { PredictionBusy.Visibility = Visibility.Collapsed; }
            using var input = new MemoryStream(prediction.Image);
            PredictionImage.Source = ProjectImageFile.Decode(input);
            currentResult = prediction;
            var task = Enum.Parse<YoloTask>(prediction.Task, ignoreCase: true);
            PredictDetails.Text = T($"{TrainingRun.TaskName(task)} · {DeviceName(device)} · 找到 {prediction.Count} 个目标", $"{TrainingRun.TaskName(task)} · {DeviceName(device)} · {prediction.Count} detections") + $" · {timer.ElapsedMilliseconds} ms" + T(" · 仅预览", " · Preview only");
            if (operation is null) StatusLine.Text = T("识别完成。", "Prediction complete.");
        });
    }

    private void SavePrediction_Click(object sender, RoutedEventArgs e)
    {
        bool snapshot = sender == CameraSnapshot || predictionActivity == Activity.LivePredict;
        if ((sender == CameraSnapshot ? CameraImage.Source : PredictionImage.Source) is not BitmapSource bitmap) return;
        var picker = new SaveFileDialog { Title = T("保存识别结果", "Save prediction result"), FileName = "prediction.png", Filter = T("PNG 图片 (*.png)|*.png", "PNG image (*.png)|*.png"), DefaultExt = ".png" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            ProjectImageFile.WritePng(bitmap, picker.FileName);
            if (!snapshot) { resultPath = picker.FileName; ResultsButton.IsEnabled = true; }
            StatusLine.Text = T($"识别结果已保存到 {picker.FileName}", $"Prediction saved to {picker.FileName}");
            ShowSuccess(T("识别结果已保存", "Prediction saved"));
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private void Guide_Click(object sender, RoutedEventArgs e) => new GuideWindow { Owner = this }.ShowDialog();

    private void OpenInWindows(string path)
    {
        try { using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception error) { ShowError(error.Message); }
    }

    private async Task DoAsync(Activity current, Func<CancellationToken, Task> perform, bool showError = true)
    {
        bool prediction = current is Activity.Predict or Activity.LivePredict or Activity.CameraPredict;
        bool canStart = current switch
        {
            Activity.Predict or Activity.LivePredict or Activity.CameraPredict => CanStartPrediction,
            Activity.Cloud => operation == null,
            Activity.Train or Activity.Weights => CanStartTraining,
            _ => !IsBusy
        };
        if (!canStart || closeAfterOperation) return;
        HideSuccess();
        if (current != Activity.Predict && predictionOperation == null) ReleaseImageSession();
        using var cancellation = new CancellationTokenSource();
        if (prediction)
        {
            predictionOperation = cancellation;
            predictionActivity = current;
            predictionUsesGpu = PredictionDevice != "cpu";
            if (current == Activity.LivePredict)
                PredictDetails.Text = T($"正在用 {DeviceName(PredictionDevice)} 准备窗口实时识别。",
                    $"Preparing live window prediction on {DeviceName(PredictionDevice)}.");
        }
        else
        {
            operation = cancellation;
            activity = current;
        }
        if (!prediction || operation is null) StatusLine.Text = current switch
        {
            Activity.Deploy or Activity.Verify or Activity.LivePredict or Activity.CameraPredict => "",
            Activity.LoadWorkspace => T("正在读取项目和训练记录…", "Loading projects and training history…"),
            Activity.Export => T("正在导出数据集。", "Exporting the dataset."),
            Activity.ImportDataset => T("正在导入数据集。", "Importing the dataset."),
            Activity.ExportOnnx => T("正在导出 ONNX。", "Exporting ONNX."),
            Activity.Cloud => T("正在处理云端任务。","Working on cloud job."),
            Activity.Weights => T("正在准备模型权重。", "Preparing model weights."),
            Activity.Train => T("正在训练模型。", "Training the model."),
            Activity.AutoAnnotation => T("正在准备自动标注。", "Preparing automatic labels."),
            Activity.DeleteProject => T("正在删除项目文件…", "Deleting project files…"),
            Activity.DeleteTrainingRun => T("正在删除训练模型…", "Deleting the trained model…"),
            _ => T("正在运行图片识别。", "Running image prediction.")
        };
        if (current == Activity.Deploy) ShowEnvironmentProgress(T("正在准备部署", "Preparing installation"), 0);
        if (current == Activity.Verify) ShowEnvironmentProgress(T("正在检查本机环境", "Checking the local environment"));
        RefreshControls();
        try
        {
            await perform(cancellation.Token);
            if (current == Activity.Verify) DeployProgressPanel.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!prediction || operation is null) StatusLine.Text = T("操作已取消。", "Operation canceled.");
            if (current == Activity.Deploy) ShowEnvironmentProgress(T("部署已取消", "Installation canceled"), (int)DeployProgress.Value);
            if (current == Activity.Verify) ShowEnvironmentProgress(T("检测已取消", "Check canceled"), showBar: false);
            if (current == Activity.Weights) TrainDetails.Text = T("模型准备已取消。", "Model preparation canceled.");
            if (current == Activity.Train) TrainDetails.Text = T("训练已停止。", "Training stopped.");
            if (current == Activity.Predict) PredictDetails.Text = T("识别已停止。", "Prediction stopped.");
            if (current == Activity.ExportOnnx) TrainDetails.Text = T("ONNX 导出已取消。", "ONNX export canceled.");
            if (current == Activity.LivePredict)
                PredictDetails.Text = T("实时识别已停止。可点击「继续」沿用本次设置。",
                    "Live prediction stopped. Select Resume to reuse these settings.");
            if (current == Activity.CameraPredict)
                CameraStatus.Text = T("摄像头已关闭。可点击「继续」沿用本次设置。",
                    "Camera closed. Select Resume to reuse these settings.");
        }
        catch (Exception error)
        {
            if (!prediction || operation is null) StatusLine.Text = T("操作失败。", "Operation failed.");
            if (current is Activity.Deploy or Activity.Verify) LogDeploy(error.Message);
            if (current == Activity.Deploy) ShowEnvironmentProgress(T("部署失败，请查看日志", "Installation failed. Check the log."), (int)DeployProgress.Value);
            if (current == Activity.Verify) ShowEnvironmentProgress(T("检测失败，请查看日志", "Check failed. See the log."), showBar: false);
            if (current == Activity.Weights) { LogTrain(error.Message); TrainDetails.Text = T("模型准备失败，请重试。", "Model preparation failed. Retry."); }
            if (current == Activity.Train) { ShowCurves(false); LogTrain(error.Message); TrainDetails.Text = T("训练失败，请查看日志。", "Training failed. Check the log."); }
            if (current == Activity.Predict) PredictDetails.Text = T("识别失败，请检查模型和输入文件。", "Prediction failed. Check the model and input files.");
            if (current == Activity.ExportOnnx) { LogTrain(error.Message); TrainDetails.Text = T("ONNX 导出失败，请查看日志。", "ONNX export failed. Check the log."); }
            if (current == Activity.LivePredict) PredictDetails.Text = T("实时识别失败。", "Live prediction failed.");
            if (current == Activity.CameraPredict)
                CameraStatus.Text = T($"摄像头实时识别已停止。{Explain(error.Message)}", $"Live camera prediction stopped. {Explain(error.Message)}");
            if (!closeAfterOperation && showError)
            {
                if (error is EnvironmentService.WheelFailure wheelError)
                    ShowWheelHelp(wheelError);
                else if (current == Activity.Deploy)
                {
                    // Let queued setup log entries reach the UI before making the feedback draft.
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (!closeAfterOperation && MessageDialog.Confirm(this, T("环境部署失败", "Environment setup failed"),
                        Explain(error.Message), T("反馈此问题", "Report this problem"), T("关闭", "Close")))
                        new FeedbackDialog(setupOutput.Latest) { Owner = this }.ShowDialog();
                }
                else ShowError(Explain(error.Message), current == Activity.Verify ? T("环境检测", "Check environment") : "YoloHelper");
            }
        }
        finally
        {
            if (current == Activity.Weights) TrainSetup.IsEnabled = true;
            if (current == Activity.Train) StopTrainingMonitor();
            if (prediction)
            {
                predictionActivity = Activity.None;
                predictionOperation = null;
                predictionUsesGpu = false;
                if (!PredictPage.IsVisible || modelPath is null) ReleaseImageSession();
            }
            else
            {
                activity = Activity.None;
                operation = null;
            }
            RefreshControls();
            if (!IsBusy)
            {
                if (closeAfterOperation) Close();
                else ScheduleUpdatePrompt();
            }
        }
    }

    private void ShowEnvironmentProgress(string stage, int? percent = null, int? downloadPercent = null, bool showBar = true)
    {
        DeployStage.Text = stage;
        DeployPercent.Text = percent is null ? "" : downloadPercent is { } downloaded
            ? T($"下载 {downloaded}% · 总体 {percent}%", $"Download {downloaded}% · Overall {percent}%")
            : T($"总体 {percent}%", $"Overall {percent}%");
        DeployPercent.Visibility = percent is null ? Visibility.Collapsed : Visibility.Visible;
        DeployProgress.IsIndeterminate = percent is null && showBar;
        DeployProgress.Value = percent ?? 0;
        DeployProgress.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        DeployProgressPanel.Visibility = Visibility.Visible;
    }

    private void RefreshAutoAnnotationButton() =>
        AutoAnnotationButton.IsEnabled = !IsBusy && project is not null && annotation.CurrentImage is not null;

    private void RefreshControls()
    {
        if (!ready) return;
        var idle = !IsBusy;
        var predictionReady = CanStartPrediction;
        var rooted = settings.Root.Length > 0;
        var installed = environment is not null;
        var hasProject = project is not null;
        RefreshTrainingRecommendation();
        RefreshProjectManagement();
        ChooseDirectory.IsEnabled = idle;
        DeployButton.IsEnabled = VerifyButton.IsEnabled = UseExistingButton.IsEnabled = idle && rooted;
        var offerGpu = cudaAvailable && !settings.ForceCpu && environment?.Device == "cpu";
        var repairModels = environment is { IsManaged: true, Checks: { } checks } && checks.Failed("cpu");
        DeployButton.Content = environmentIssue?.Action ?? (repairModels ? T("修复环境", "Repair environment")
            : offerGpu ? T("部署 GPU 环境", "Set up GPU")
            : environment is { IsManaged: false } ? T("切换到内置环境", "Use managed environment")
            : T("一键部署环境", "Install environment"));
        DeployButton.Visibility = installed && environment!.IsManaged && !offerGpu && !repairModels ? Visibility.Collapsed : Visibility.Visible;
        OpenWelcome.IsEnabled = idle;
        EnvironmentTools.IsEnabled = OpenWheelFolderButton.IsEnabled = idle && rooted;
        ClearExistingButton.IsEnabled = idle;
        ExistingEnvironmentRow.Visibility = settings.ExistingPython is null ? Visibility.Collapsed : Visibility.Visible;
        ExistingEnvironmentPath.Text = settings.ExistingPython;
        var preparingEnvironment = activity is Activity.Deploy or Activity.Verify;
        LastCheck.Text = preparingEnvironment ? "" : LastCheckText;
        RefreshModelChecks(preparingEnvironment);
        CancelDeploy.Visibility = preparingEnvironment || activity == Activity.LoadWorkspace ? Visibility.Visible : Visibility.Collapsed;
        ProjectManagerList.IsEnabled = ProjectModelsList.IsEnabled = predictionReady;
        StopTrain.IsEnabled = activity is Activity.Train or Activity.ExportOnnx or Activity.Weights;
        RefreshWeightChoice();
        bool predictionCanStop = predictionOperation is not null;
        StopPredict.Content = predictionCanStop || lastLiveOptions is null
            ? T("停止", "Stop")
            : T("继续", "Resume");
        StopPredict.IsEnabled = predictionCanStop || predictionReady && installed && modelPath is not null && lastLiveOptions is not null;
        StopPredict.Visibility = StopPredict.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        CpuCheck.IsEnabled = idle;
        AugmentationName.Text = CurrentAugmentation.Name;
        annotation.Recheck.IsEnabled = QualityButton.IsEnabled = AugmentationButton.IsEnabled = idle && hasProject;
        LabelProjects.IsEnabled = TrainProjects.IsEnabled = idle && projects.Count > 0;
        TrainingParameters.IsEnabled = activity != Activity.LoadWorkspace;
        NewProjectButton.IsEnabled = EmptyNewProjectButton.IsEnabled = idle && rooted;
        ExportButton.IsEnabled = ImportDatasetButton.IsEnabled = ScreenshotButton.IsEnabled = idle && hasProject;
        HotkeyButton.IsEnabled = predictionActivity != Activity.LivePredict;
        AnnotationHost.IsEnabled = activity is not (Activity.LoadWorkspace or Activity.Cloud or Activity.Train or Activity.Export or Activity.AutoAnnotation or Activity.DeleteProject or Activity.ImportDataset);
        ImportDatasetProgressPanel.Visibility = activity == Activity.ImportDataset ? Visibility.Visible : Visibility.Collapsed;
        StopAutoAnnotation.Visibility = activity == Activity.AutoAnnotation ? Visibility.Visible : Visibility.Collapsed;
        LabelTools.IsEnabled = idle && hasProject;
        RefreshAutoAnnotationButton();
        AdvancedTrainingButton.IsEnabled = idle && hasProject;
        ResumeTrainingButton.IsEnabled = TrainButton.IsEnabled = CanStartTraining && installed && hasProject;
        TrainButton.ToolTip = GpuPredictionBlocksTraining
            ? T("请先停止正在使用显卡的识别，再开始训练。", "Stop GPU prediction before starting training.")
            : !hasProject ? T("请先在项目页新建或选择项目。", "Create or select a project on the Projects page first.")
            : !installed ? T("请先在部署页检测或安装本机环境。", "Check or install a local environment on the Setup page first.")
            : null;
        ExportOnnxButton.IsEnabled = idle && installed;
        RefreshCloud();
        OpenLastRun.IsEnabled = RecentRun(project) is not null;
        RefreshTrainingReportButtons();
        RefreshHistoryAvailability();
        ModelFileButton.IsEnabled = PictureButton.IsEnabled = predictionReady;
        PredictButton.IsEnabled = predictionReady && installed && modelPath is not null && picturePath is not null;
        PredictButton.ToolTip = !predictionReady ? null
            : !installed ? T("请先在部署页检测或安装本机环境。", "Check or install a local environment on the Setup page first.")
            : modelPath is null ? T("请先选择历史模型或本地模型。", "Choose a model from history or browse for a local model.")
            : picturePath is null ? T("请先选择要识别的图片。", "Choose an image to run prediction.")
            : null;
        LivePredictButton.IsEnabled = predictionReady && installed && modelPath is not null;
        PredictionOptions.IsEnabled = predictionReady;
        SaveMedia.IsEnabled = predictionReady;
        ResultsButton.IsEnabled = predictionReady && resultPath != null;
        ExportResults.IsEnabled = predictionReady && currentResult != null && (mediaPreview is null || modelPath != null);
        ResultActions.IsEnabled = predictionReady && currentResult != null;
        MediaActions.IsEnabled = VideoButton.IsEnabled = FolderButton.IsEnabled = CameraPredictButton.IsEnabled = predictionReady && installed && modelPath is not null;
        SavePrediction.IsEnabled = predictionReady && currentResult is not null;
        RefreshCameraControls();

        var (title, detail) = activity switch
        {
            Activity.LoadWorkspace => (T("正在读取工作目录", "Loading workspace"), T("正在读取项目和训练记录。", "Reading projects and training history.")),
            Activity.Deploy => (T("正在部署环境", "Installing environment"), T("详细信息见下方日志。", "See the log below for details.")),
            Activity.Verify => (T("正在检测环境", "Checking environment"), T("正在离线验证 Python、计算设备和三代检测模型。", "Checking Python, devices and three detection model families offline.")),
            _ when environmentIssue is { } issue => (issue.Title, issue.Details),
            _ when environment?.Checks?.Failed(CurrentDevice) == true =>
                (T("部分模型未通过检测", "Model checks failed"), environment.Description +
                    (CurrentDevice != "cpu" && !environment.Checks.Failed("cpu")
                        ? T("\n可切换 CPU 或释放显存后重新检测。", "\nTry CPU or free GPU memory and check again.")
                        : T("\n查看日志，可修复或切换环境。", "\nSee the log. Repair or switch environments."))),
            _ when !settings.ForceCpu && environment is { DriverAdvice: { } advice } =>
                (T("CPU 可用，建议更新驱动", "CPU ready · Update driver"), $"{environment.Description}\n{advice}"),
            _ when offerGpu && environment is { } cpu => (T("CPU 可用，可启用 GPU", "CPU ready · GPU available"),
                cpu.Description + T("\n驱动匹配 CUDA，可尝试部署 GPU 环境。", "\nThe driver supports CUDA. You can try GPU setup.")),
            _ when environment is { CudaFallback: true } fallback => (T("已回退到 CPU", "Using CPU fallback"),
                $"{fallback.Description}\n{T("CUDA 部署未完成。可查看日志，或准备匹配的安装包后重新部署。",
                    "CUDA setup did not complete. Check the log or provide matching wheels and redeploy.")}"),
            _ when environment is { } detected => (detected.IsManaged ? T("环境已就绪", "Environment ready") : T("已有环境可用", "Existing environment ready"), $"{detected.Description}{(settings.ForceCpu ? T(" · 当前设置使用 CPU", " · CPU mode enabled") : "")}"),
            _ when rooted => (T("未找到兼容环境", "No compatible environment"), T("可离线检测或选择已有环境。新装环境需要联网。", "Check for an existing environment offline. Installing a new one requires internet access.")),
            _ => (T("需要工作目录", "Workspace required"), T("请选择一个可写的英文目录。", "Choose a writable folder with an ASCII path."))
        };
        var hint = !preparingEnvironment && environmentIssue is { } problem
            ? problem.Managed ? T("更新或修复内置环境，保留项目和模型。", "Update or repair the managed environment. Projects and models are preserved.")
                : T("保留原环境，验证通过后切换到内置环境。", "Keep the original environment and switch after verification.")
            : "";
        SetupHint.Visibility = hint.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SetupHint.Text = hint;
        DeployStateTitle.Text = title;
        DeployDetails.Text = detail;
        DeployStateDot.Fill = preparingEnvironment ? Brushes.RoyalBlue : installed && environment?.Checks?.Failed(CurrentDevice) != true ? Brushes.SeaGreen : Brushes.DarkGoldenrod;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => operation?.Cancel();

    private void ShowSuccess(string message)
    {
        if (windowClosed || closeAfterOperation) return;
        successToastTimer.Stop();
        SuccessToastText.Text = message;
        SuccessToast.Visibility = Visibility.Visible;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(SuccessToastText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        successToastTimer.Start();
    }

    private void HideSuccess()
    {
        successToastTimer.Stop();
        SuccessToast.Visibility = Visibility.Collapsed;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // The update dialog already asks about unfinished annotations before installing.
        if (!closeAfterOperation && !updateDialogOpen && annotation.HasPendingProjectWork &&
            !MessageDialog.Confirm(this, T("退出 YoloHelper", "Exit YoloHelper"),
                T("还有未完成的标注或未应用的候选。要放弃并退出吗？",
                    "You have unfinished annotations or unapplied suggestions. Discard them and exit?"),
                T("放弃并退出", "Discard and exit")))
        {
            e.Cancel = true;
            return;
        }
        if (!closeAfterOperation && !ConfirmCloudExit()) { e.Cancel=true; return; }
        if (IsBusy)
        {
            e.Cancel = true;
            if (activity == Activity.LoadWorkspace)
            {
                closeAfterOperation = true;
                operation?.Cancel();
                return;
            }
            if (activity is Activity.DeleteProject or Activity.DeleteTrainingRun)
            {
                closeAfterOperation = true;
                return;
            }
            if (closeAfterOperation || !MessageDialog.Confirm(this, T("退出 YoloHelper", "Exit YoloHelper"),
                    T("还有操作在运行。停止当前任务并退出吗？", "Tasks are still running. Stop them and exit?"),
                    T("停止并退出", "Stop and exit"))) return;
            if (IsBusy)
            {
                closeAfterOperation = true;
                operation?.Cancel();
                predictionOperation?.Cancel();
                return;
            }
            e.Cancel = false;
        }
        SaveTraining();
        DisconnectCloud();
        hotkey?.Dispose();
    }

    private readonly LogBuffer setupOutput;
    private readonly LogBuffer trainingOutput;
    private void LogDeploy(string message) => setupOutput.WriteLine(message);
    private void LogTrain(string message) => trainingOutput.WriteLine(message);

    private void SaveSettings()
    {
        try { settings.Save(); }
        catch (Exception error) { ShowError(T($"未能保存设置。{error.Message}", $"Could not save settings. {error.Message}")); }
    }

    private void ShowError(string message, string title = "YoloHelper") => MessageDialog.ShowNotice(this, title, message, warning: true);
}
