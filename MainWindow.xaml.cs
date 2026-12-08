using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using YoloStudio.Annotation;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow : Window
{
    private enum Activity { None, Deploy, Verify, Export, Train, Predict, AutoAnnotation }

    private readonly StudioSettings settings = StudioSettings.Load();
    private readonly AnnotationView annotation = new();
    private IReadOnlyList<AnnotationProject> projects = [];
    private AnnotationProject? project;
    private EnvironmentStatus? environment;
    private TrainingRun? latestRun;
    private ScreenshotHotkey? hotkey;
    private bool regionHotkeyRegistered;
    private bool fullScreenHotkeyRegistered;
    private CancellationTokenSource? operation;
    private Activity activity;
    private string? modelPath;
    private string? picturePath;
    private string? resultPath;
    private bool ready;
    private bool synchronizing;
    private bool capturing;
    private bool closeAfterOperation;

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        AnnotationHost.Content = annotation;
        annotation.CurrentImageChanged += (_, _) => RefreshControls();
        annotation.AutoRegionSelected += (name, region) => _ = RunAutoAnnotationAsync(null, null, 0, new AutoAnnotationRegion(name, region));
        ModelSize.ItemsSource = new[] { "n", "s", "m", "l", "x" };
        ModelSize.SelectedIndex = 0;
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
            updateCheck?.Cancel();
        };
        Navigate("deploy");
    }

    private async void InitializeAsync(object sender, RoutedEventArgs e)
    {
        if (ready) return;
        ready = true;
        if (!StudioSettings.TryPrepare(settings.Root, out _)) settings.Root = StudioSettings.DefaultRoot();
        LoadRoot();
        if (!App.SuppressAutomaticUpdateCheck) _ = CheckForUpdatesAsync(manual: false);
        if (settings.Root.Length > 0) await VerifyAsync();
    }

    private void LoadRoot()
    {
        RootPath.Text = settings.Root;
        environment = null;
        picturePath = resultPath = modelPath = null;
        PredictionImage.Source = null;
        NoPrediction.Visibility = Visibility.Visible;
        ModelPathHint.Text = "从训练历史选择一个模型，或指定本地 .pt 文件。";
        PredictDetails.Text = "";
        DeployLog.Clear();
        TrainLog.Clear();
        TrainProgress.Value = 0;
        TrainDetails.Text = "";
        SelectProject(null);
        try
        {
            projects = settings.Root.Length == 0 ? [] : new ProjectStore(settings.Root).LoadProjects();
            BindProjects(projects.FirstOrDefault());
            RefreshHistory();
        }
        catch (Exception error)
        {
            BindProjects(null);
            StatusLine.Text = $"读取目录失败。{error.Message}";
        }
        RefreshControls();
    }

    private void Navigate_Click(object sender, RoutedEventArgs e) => Navigate((string)((Button)sender).Tag);

    private void Navigate(string page)
    {
        var workbench = page == "label";
        if (workbench && LabelPage.Visibility == Visibility.Collapsed && activity is Activity.None or Activity.Verify)
            StatusLine.Text = "";
        PageHeading.Visibility = workbench ? Visibility.Collapsed : Visibility.Visible;
        HeaderProject.Visibility = page == "train" ? Visibility.Visible : Visibility.Collapsed;
        DeployPage.Visibility = page == "deploy" ? Visibility.Visible : Visibility.Collapsed;
        LabelPage.Visibility = workbench ? Visibility.Visible : Visibility.Collapsed;
        TrainPage.Visibility = page == "train" ? Visibility.Visible : Visibility.Collapsed;
        PredictPage.Visibility = page == "predict" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { DeployNav, LabelNav, TrainNav, PredictNav })
        {
            var selected = (string)button.Tag == page;
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected ? "当前页面" : "");
            if (selected) PageTitle.Text = System.Windows.Automation.AutomationProperties.GetName(button);
        }
    }

    private void ChooseDirectory_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择可写的英文目录，例如 C:\\YoloHelper" };
        if (Directory.Exists(settings.Root)) picker.InitialDirectory = settings.Root;
        if (picker.ShowDialog(this) != true) return;
        if (!StudioSettings.TryPrepare(picker.FolderName, out var error)) { ShowError(error); return; }
        settings.Root = picker.FolderName;
        SaveSettings();
        LoadRoot();
        _ = VerifyAsync();
    }

    private void CpuCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        settings.ForceCpu = CpuCheck.IsChecked == true;
        SaveSettings();
        RefreshControls();
    }

    private string CurrentDevice => settings.ForceCpu ? "cpu" : environment?.Device ?? "cpu";

    private async Task VerifyAsync(bool showResult = false, string? candidate = null)
    {
        var completed = false;
        await DoAsync(Activity.Verify, async ct =>
        {
            if (candidate is null) environment = null;
            environment = await new EnvironmentService(settings.Root).VerifyAsync(LogDeploy, ct, candidate ?? settings.ExistingPython,
                searchRegistered: showResult);
            if (candidate is not null && environment is { } selected)
            {
                settings.ExistingPython = selected.PythonExecutable;
                SaveSettings();
            }
            if (showResult)
                LogDeploy(environment is { } detected ? $"环境检测通过。{detected.Description}" : "未找到兼容的 YOLOv8 环境。");
            StatusLine.Text = "";
            completed = true;
        }, showError: showResult);

        if (showResult && completed && !closeAfterOperation)
        {
            var message = environment is { } installed
                ? $"{(installed.IsManaged ? "内置环境已就绪。" : "已有环境可直接使用。")}\n\n{installed.Description}{(settings.ForceCpu ? "\n当前设置为使用 CPU。" : "")}\n\n{installed.PythonExecutable}"
                : "未找到兼容的 YOLOv8 环境。\n\n点击「查找已有环境」查看 Conda 清单，或手动选择 python.exe。没有环境时可点击「一键部署环境」。";
            MessageBox.Show(this, message, "环境检测", MessageBoxButton.OK,
                environment is null ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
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
        var picker = new OpenFileDialog { Title = "选择已有 YOLO 环境中的 python.exe", Filter = "Python (python.exe)|python.exe", FileName = "python.exe" };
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

    private async void Deploy_Click(object sender, RoutedEventArgs e)
    {
        DeployLog.Clear();
        await DoAsync(Activity.Deploy, async ct =>
        {
            environment = await new EnvironmentService(settings.Root).DeployAsync(LogDeploy, ct);
            if (settings.ExistingPython is not null)
            {
                settings.ExistingPython = null;
                SaveSettings();
            }
        });
    }

    private void BindProjects(AnnotationProject? selected)
    {
        synchronizing = true;
        LabelProjects.ItemsSource = projects;
        TrainProjects.ItemsSource = projects;
        synchronizing = false;
        SelectProject(selected);
    }

    private void SelectProject(AnnotationProject? selected)
    {
        synchronizing = true;
        LabelProjects.SelectedItem = selected;
        TrainProjects.SelectedItem = selected;
        synchronizing = false;
        if (!ReferenceEquals(project, selected))
        {
            project = selected;
            annotation.SetProject(project);
        }
        NoProject.Visibility = project is null ? Visibility.Visible : Visibility.Collapsed;
        AnnotationHost.Visibility = project is null ? Visibility.Collapsed : Visibility.Visible;
        HeaderProject.Text = project is null ? "" : $"{project.Name} · {TrainingRun.TaskName(project.Task)}";
        RefreshControls();
    }

    private void LabelProjects_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !synchronizing) SelectProject(LabelProjects.SelectedItem as AnnotationProject);
    }

    private void TrainProjects_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !synchronizing) SelectProject(TrainProjects.SelectedItem as AnnotationProject);
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ProjectDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var created = new ProjectStore(settings.Root).Create(dialog.ProjectName, dialog.Task, dialog.Keypoints);
            projects = [.. projects, created];
            BindProjects(created);
            StatusLine.Text = "项目已创建。可以添加图片、文件夹或截图。";
        }
        catch (Exception error) { ShowError(error.Message); }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (project is not { } selected) return;
        var picker = new OpenFolderDialog { Title = "选择数据集导出的上级目录" };
        if (picker.ShowDialog(this) != true) return;
        var path = Path.Combine(picker.FolderName, $"yolo-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
        await DoAsync(Activity.Export, async ct =>
        {
            var dataset = await Task.Run(() => DatasetExporter.Export(selected, path, ct), ct);
            StatusLine.Text = $"已导出训练集 {dataset.TrainCount} 张，验证集 {dataset.ValidationCount} 张。目录为 {path}";
        });
    }

    private void SetHotkeyDisplay()
    {
        var full = $"快速全屏截图  {settings.FullScreenScreenshot.Display}{(fullScreenHotkeyRegistered ? "" : "（未注册）")}";
        var region = $"指定区域截图  {settings.Screenshot.Display}{(regionHotkeyRegistered ? "" : "（未注册）")}";
        HotkeyButton.ToolTip = $"{full}\n{region}\n单击更改截图热键。";
    }

    private void Hotkey_Click(object sender, RoutedEventArgs e)
    {
        var window = new ScreenshotModesDialog(settings.Screenshot, settings.FullScreenScreenshot, RegisterScreenshotHotkey) { Owner = this };
        capturing = true;
        try { window.ShowDialog(); }
        finally
        {
            capturing = false;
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
        if (capturing || updateDialogOpen || (activity is Activity.Train or Activity.Export or Activity.AutoAnnotation) || !IsEnabled) return;
        if (project is null)
        {
            Navigate("label");
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            StatusLine.Text = "请先新建或选择一个标注项目。";
            return;
        }
        capturing = true;
        string? path = null;
        try
        {
            var fullScreen = mode == ScreenshotMode.FullScreen;
            var image = fullScreen ? RegionCapture.CaptureFullScreen() : RegionCapture.Select();
            if (image is null) return;
            var directory = Path.Combine(settings.Root, "temp");
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, $"{(fullScreen ? "screen" : "region")}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}.png");
            ProjectImageFile.WritePng(image, path);
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Navigate("label");
            if (annotation.ImportFiles([path]) > 0) StatusLine.Text = fullScreen ? "全屏截图已加入当前项目。" : "区域截图已加入当前项目。";
        }
        catch (Exception error) { ShowError(error.Message); }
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
        ModelHint.Text = (ModelSize.SelectedItem as string) switch
        {
            "s" => "轻量应用。在训练速度和模型容量之间取平衡。",
            "m" => "适合有独立显卡的常规训练，建议先确认显存是否够用。",
            "l" => "适合显存较充裕时做效果对照，训练时间更长。",
            "x" => "这一系列中容量最大，适合显存和训练时间充足时使用。",
            _ => "最小模型。适合快速验证、CPU 和第一次训练。"
        };
    }

    private async void Train_Click(object sender, RoutedEventArgs e)
    {
        if (project is not { } selected || environment is not { } installed) return;
        if (!int.TryParse(Epochs.Text, out var epochs) || epochs < 1 ||
            !int.TryParse(ImageSize.Text, out var size) || size < 32 || size % 32 != 0 ||
            !int.TryParse(Batch.Text, out var batch) || batch < 1)
        {
            ShowError("轮数和批量大小须为正整数，图片尺寸须为 32 的正整数倍。");
            return;
        }
        var variant = (string)ModelSize.SelectedItem;
        var device = CurrentDevice;
        TrainLog.Clear();
        TrainProgress.Maximum = epochs;
        TrainProgress.Value = 0;
        TrainDetails.Text = $"正在用 {DeviceName(device)} 准备数据集。";
        await DoAsync(Activity.Train, async ct =>
        {
            var run = await YoloRunner.TrainAsync(installed, device, selected, variant, epochs, size, batch, LogTrain, (done, total) =>
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    TrainProgress.Value = Math.Min(done, total);
                    TrainDetails.Text = $"{DeviceName(device)} · 已完成 {Math.Min(done, total)} / {total} 轮";
                });
            }, ct);
            TrainDetails.Text = "训练完成，模型已加入识别历史。";
            StatusLine.Text = $"模型已保存至 {run.WeightPath}";
            RefreshHistory(run.WeightPath);
        });
    }

    private static string DeviceName(string device) => device == "cpu" ? "CPU" : $"CUDA 显卡 {device}";

    private void RefreshHistory(string? selectPath = null)
    {
        var runs = settings.Root.Length == 0 ? [] : YoloRunner.GetHistory(settings.Root);
        latestRun = runs.FirstOrDefault();
        synchronizing = true;
        History.ItemsSource = runs;
        History.SelectedItem = runs.FirstOrDefault(run => run.WeightPath == (selectPath ?? modelPath)) ??
            (modelPath is null ? latestRun : null);
        synchronizing = false;
        if (History.SelectedItem is TrainingRun selected) SetModel(selected.WeightPath, selected.DisplayName);
    }

    private void History_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!synchronizing && History.SelectedItem is TrainingRun run) SetModel(run.WeightPath, run.DisplayName);
    }

    private void OpenLastRun_Click(object sender, RoutedEventArgs e)
    {
        if (latestRun is { } run) OpenInWindows(run.OutputDirectory);
    }

    private void ModelFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择 Ultralytics 模型", Filter = "Ultralytics 权重 (*.pt)|*.pt" };
        if (picker.ShowDialog(this) != true) return;
        History.SelectedIndex = -1;
        SetModel(picker.FileName, picker.FileName);
    }

    private void SetModel(string path, string caption)
    {
        if (modelPath != path && resultPath is not null)
        {
            resultPath = null;
            PredictionImage.Source = null;
            NoPrediction.Visibility = Visibility.Visible;
            if (picturePath is { } image)
            {
                try { PreviewPicture(image); }
                catch (Exception error) { picturePath = null; PredictDetails.Text = error.Message; }
            }
        }
        modelPath = path;
        ModelPathHint.Text = caption;
        ModelPathHint.ToolTip = path;
        RefreshControls();
    }

    private void Picture_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择要识别的图片", Filter = "图片 (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            PreviewPicture(picker.FileName);
            picturePath = picker.FileName;
            resultPath = null;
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
        if (environment is not { } installed || modelPath is not { } model || picturePath is not { } image) return;
        if (!File.Exists(model) || !File.Exists(image)) { ShowError("模型或图片文件已移动，请重新选择。"); return; }
        resultPath = null;
        var device = CurrentDevice;
        PredictDetails.Text = $"正在使用 {DeviceName(device)} 识别。";
        await DoAsync(Activity.Predict, async ct =>
        {
            var prediction = await YoloRunner.PredictAsync(installed, device, model, image, _ => { }, ct);
            using var input = File.OpenRead(prediction.Output);
            PredictionImage.Source = ProjectImageFile.Decode(input);
            resultPath = prediction.Output;
            var task = Enum.Parse<YoloTask>(prediction.Task, ignoreCase: true);
            PredictDetails.Text = $"{TrainingRun.TaskName(task)} · {DeviceName(device)} · 找到 {prediction.Count} 个目标";
            StatusLine.Text = "识别完成。";
        });
    }

    private void SavePrediction_Click(object sender, RoutedEventArgs e)
    {
        if (resultPath is not { } path) return;
        var picker = new SaveFileDialog { Title = "保存识别结果", FileName = "prediction.png", Filter = "PNG 图片 (*.png)|*.png", DefaultExt = ".png" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (!string.Equals(path, picker.FileName, StringComparison.OrdinalIgnoreCase)) File.Copy(path, picker.FileName, overwrite: true);
            StatusLine.Text = $"识别结果已保存到 {picker.FileName}";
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
        if (operation is not null) return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        activity = current;
        StatusLine.Text = current switch
        {
            Activity.Deploy or Activity.Verify => "",
            Activity.Export => "正在导出数据集。",
            Activity.Train => "正在训练模型。",
            Activity.AutoAnnotation => "正在准备自动标注。",
            _ => "正在运行图片识别。"
        };
        RefreshControls();
        try { await perform(cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusLine.Text = "操作已取消。";
            if (current == Activity.Train) TrainDetails.Text = "训练已停止。";
            if (current == Activity.Predict) PredictDetails.Text = "识别已停止。";
        }
        catch (Exception error)
        {
            StatusLine.Text = "操作失败。";
            if (current is Activity.Deploy or Activity.Verify) LogDeploy(error.Message);
            if (current == Activity.Train) { LogTrain(error.Message); TrainDetails.Text = "训练失败，请查看日志。"; }
            if (current == Activity.Predict) PredictDetails.Text = "识别失败，请检查所选权重和图片。";
            if (!closeAfterOperation && showError) ShowError(error.Message, current == Activity.Verify ? "环境检测" : "YoloHelper");
        }
        finally
        {
            activity = Activity.None;
            operation = null;
            RefreshControls();
            if (closeAfterOperation) Close();
            else ScheduleUpdatePrompt();
        }
    }

    private void RefreshControls()
    {
        if (!ready) return;
        var idle = operation is null;
        var rooted = settings.Root.Length > 0;
        var installed = environment is not null;
        var hasProject = project is not null;
        ChooseDirectory.IsEnabled = idle;
        DeployButton.IsEnabled = VerifyButton.IsEnabled = UseExistingButton.IsEnabled = idle && rooted;
        ClearExistingButton.IsEnabled = idle;
        ExistingEnvironmentRow.Visibility = settings.ExistingPython is null ? Visibility.Collapsed : Visibility.Visible;
        ExistingEnvironmentPath.Text = settings.ExistingPython;
        var preparingEnvironment = activity is Activity.Deploy or Activity.Verify;
        CancelDeploy.Visibility = DeployProgress.Visibility = preparingEnvironment ? Visibility.Visible : Visibility.Collapsed;
        StopTrain.IsEnabled = activity == Activity.Train;
        StopPredict.IsEnabled = activity == Activity.Predict;
        CpuCheck.IsEnabled = idle;
        LabelProjects.IsEnabled = TrainProjects.IsEnabled = idle;
        NewProjectButton.IsEnabled = EmptyNewProjectButton.IsEnabled = idle && rooted;
        ExportButton.IsEnabled = ScreenshotButton.IsEnabled = idle && hasProject;
        AnnotationHost.IsEnabled = activity is not (Activity.Train or Activity.Export or Activity.AutoAnnotation);
        StopAutoAnnotation.Visibility = activity == Activity.AutoAnnotation ? Visibility.Visible : Visibility.Collapsed;
        AutoAnnotationButton.IsEnabled = idle && hasProject && annotation.CurrentImage is not null;
        TrainButton.IsEnabled = idle && installed && hasProject;
        OpenLastRun.IsEnabled = latestRun is not null;
        History.IsEnabled = ModelFileButton.IsEnabled = PictureButton.IsEnabled = idle;
        PredictButton.IsEnabled = idle && installed && modelPath is not null && picturePath is not null;
        SavePrediction.IsEnabled = idle && resultPath is not null;

        var (title, detail) = activity switch
        {
            Activity.Deploy => ("正在部署环境", "下载进度和安装步骤见下方日志。"),
            Activity.Verify => ("正在检测环境", "正在检查本机的 Python、PyTorch 和可用计算设备。"),
            _ when environment is { } detected => (detected.IsManaged ? "环境已就绪" : "已有环境可用", $"{detected.Description}{(settings.ForceCpu ? " · 当前设置使用 CPU" : "")}"),
            _ when rooted => ("未找到兼容环境", "可离线检测或选择已有环境。新装环境需要联网。"),
            _ => ("需要工作目录", "请选择一个可写的英文目录。")
        };
        DeployStateTitle.Text = title;
        DeployDetails.Text = detail;
        DeployStateDot.Fill = preparingEnvironment ? Brushes.RoyalBlue : installed ? Brushes.SeaGreen : Brushes.DarkGoldenrod;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => operation?.Cancel();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (operation is not null)
        {
            e.Cancel = true;
            if (closeAfterOperation || MessageBox.Show(this, "当前操作还在运行。停止操作并退出吗？", Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            closeAfterOperation = true;
            operation?.Cancel();
            return;
        }
        hotkey?.Dispose();
    }

    private void LogDeploy(string message) => AppendLog(DeployLog, message);
    private void LogTrain(string message) => AppendLog(TrainLog, message);

    private void AppendLog(TextBox control, string message)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (control.Text.Length > 60_000) control.Text = control.Text[^40_000..];
            control.AppendText(message + System.Environment.NewLine);
            control.ScrollToEnd();
        });
    }

    private void SaveSettings()
    {
        try { settings.Save(); }
        catch (Exception error) { ShowError($"未能保存设置。{error.Message}"); }
    }

    private void ShowError(string message, string title = "YoloHelper") => MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
}
