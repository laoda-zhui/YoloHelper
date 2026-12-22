using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed record LiveOptions(LiveWindow Window, Rect? Region, double Confidence, LiveAction Action, string? TriggerClass,
    LiveKeyBinding KeyBinding, int? RepeatMilliseconds)
{
    public bool AvoidMouseConflicts { get; init; }
}

internal sealed partial class LivePredictionDialog : DialogWindow
{
    private sealed record TriggerClassOption(string Caption, string? Name);

    private readonly ComboBox windows = new() { DisplayMemberPath = nameof(LiveWindow.Title) };
    private readonly TextBox confidence = new() { Text = 0.4.ToString(CultureInfo.CurrentCulture) };
    private readonly ComboBox actions = new() { DisplayMemberPath = "Value", SelectedValuePath = "Key" };
    private readonly ComboBox label = new() { DisplayMemberPath = nameof(TriggerClassOption.Caption), IsTextSearchEnabled = true };
    private readonly LiveKeyCapture keys;
    private readonly TextBlock classStatus = new() { Margin = new Thickness(0, -4, 0, 10) };
    private readonly ComboBox timing = new() { ItemsSource = new[] { T("出现时执行一次", "Once per appearance"), T("持续出现时重复", "Repeat while detected") }, SelectedIndex = 0 };
    private readonly TextBox interval = new() { Text = "750" };
    private readonly CheckBox avoidMouseConflicts = new()
    {
        Content = T("避免鼠标冲突", "Avoid mouse conflicts"),
        ToolTip = T("移动鼠标、滚动或按住鼠标键时跳过自动点击。鼠标空闲约 350 毫秒后可继续触发。",
            "Skip automatic clicks while the mouse moves, scrolls, or a button is held. Clicks can resume after about 350 ms of mouse inactivity."),
        Margin = new Thickness(0, 0, 0, 10)
    };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? classLoad;
    private bool refreshingWindows;
    public LiveOptions? Options { get; private set; }

    public LivePredictionDialog(string modelPath, Func<CancellationToken, Task<ModelClassInfo>> readModelClasses,
        HotkeyBinding regionShortcut, HotkeyBinding fullScreenShortcut)
    {
        keys = new LiveKeyCapture(regionShortcut, fullScreenShortcut);
        Title = T("窗口实时识别", "Live window prediction");
        Width = 520;
        SizeToContent = SizeToContent.Height;
        var layout = new DockPanel { Margin = new Thickness(22) };
        Content = layout;
        var panel = new StackPanel();

        var model = new TextBox { Text = modelPath, IsReadOnly = true, ToolTip = modelPath };
        Field(panel, T("当前权重文件", "Current weights file"), model);
        classStatus.SetResourceReference(StyleProperty, "Hint");
        AutomationProperties.SetLiveSetting(classStatus, AutomationLiveSetting.Polite);
        panel.Children.Add(classStatus);
        var retryClasses = new Button
        {
            Content = T("重新读取类别", "Retry reading classes"), Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10)
        };
        panel.Children.Add(retryClasses);

        var pickWindow = CreateWindowPickerButton();
        var targetRow = new DockPanel();
        DockPanel.SetDock(pickWindow, Dock.Right);
        targetRow.Children.Add(pickWindow);
        targetRow.Children.Add(windows);
        Field(panel, T("目标窗口", "Target window"), targetRow);
        AutomationProperties.SetName(windows, T("目标窗口", "Target window"));
        panel.Children.Add(windowPickerHint);
        panel.Children.Add(CreateRegionControls());
        RefreshWindows();
        windows.DropDownOpened += (_, _) => RefreshWindows();

        var slider = new Slider
        {
            Minimum = 0, Maximum = 1, Value = 0.4, TickFrequency = 0.01,
            SmallChange = 0.01, LargeChange = 0.1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
            VerticalAlignment = VerticalAlignment.Center
        };
        confidence.Width = 70;
        confidence.Margin = new Thickness(12, 0, 0, 0);
        AutomationProperties.SetName(slider, T("置信度滑块", "Confidence slider"));
        AutomationProperties.SetName(confidence, T("置信度数值", "Confidence value"));
        var confidenceRow = new DockPanel();
        DockPanel.SetDock(confidence, Dock.Right);
        confidenceRow.Children.Add(confidence);
        confidenceRow.Children.Add(slider);
        Field(panel, T("置信度阈值（0–1）", "Confidence threshold (0–1)"), confidenceRow);
        var confidenceHint = new TextBlock
        {
            Text = T("阈值越高，显示结果和触发动作的条件越严格。", "A higher threshold makes previews and action triggers more selective."),
            Margin = new Thickness(0, -5, 0, 10)
        };
        confidenceHint.SetResourceReference(StyleProperty, "Hint");
        panel.Children.Add(confidenceHint);

        bool syncingSlider = false;
        confidence.TextChanged += (_, _) =>
        {
            if (!TryReadConfidence(out double value)) return;
            syncingSlider = true;
            slider.Value = value;
            syncingSlider = false;
        };
        slider.ValueChanged += (_, e) =>
        {
            if (!syncingSlider) confidence.Text = e.NewValue.ToString("0.00", CultureInfo.CurrentCulture);
        };
        actions.ItemsSource = new Dictionary<LiveAction, string>
        {
            [LiveAction.None] = T("仅预览", "Preview only"),
            [LiveAction.LeftClick] = T("在目标中心左键点击", "Left-click the detection center"),
            [LiveAction.RightClick] = T("在目标中心右键点击", "Right-click the detection center"),
            [LiveAction.KeyPress] = T("按指定按键", "Press a shortcut")
        };
        actions.SelectedValue = LiveAction.None;
        Field(panel, T("检测后动作", "Detection action"), actions);
        var rule = new StackPanel();
        panel.Children.Add(rule);
        label.Items.Add(new TriggerClassOption(T("所有类别（任一目标）", "All classes (any detection)"), null));
        Field(rule, T("标签类别", "Label class"), label);
        label.ToolTip = T("类名来自当前权重。「所有类别」只匹配当前模型检测到的目标。",
            "Class names come from the selected weights. All classes matches detections from this model.");
        var keyRow = Field(rule, T("按键或组合键", "Key or key combination"), keys);
        Field(rule, T("触发方式", "Trigger"), timing);
        var intervalRow = Field(rule, T("重复间隔（毫秒，200–10000）", "Repeat interval (ms, 200–10000)"), interval);
        rule.Children.Add(avoidMouseConflicts);
        void RefreshRule()
        {
            rule.Visibility = actions.SelectedValue is LiveAction.None ? Visibility.Collapsed : Visibility.Visible;
            keyRow.Visibility = actions.SelectedValue is LiveAction.KeyPress ? Visibility.Visible : Visibility.Collapsed;
            intervalRow.Visibility = timing.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            avoidMouseConflicts.Visibility = actions.SelectedValue is LiveAction.LeftClick or LiveAction.RightClick
                ? Visibility.Visible : Visibility.Collapsed;
        }
        bool classesRead = false;
        async Task LoadClassesAsync()
        {
            if (classesRead || classLoad is not null) return;
            using var cancellation = new CancellationTokenSource();
            classLoad = cancellation;
            retryClasses.Visibility = Visibility.Collapsed;
            classStatus.ClearValue(TextBlock.ForegroundProperty);
            classStatus.Text = T("正在读取模型类别…", "Reading model classes…");
            try
            {
                var info = await readModelClasses(cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                foreach (string name in info.Names) label.Items.Add(new TriggerClassOption(name, name));
                if (info.Names.Length == 1 && label.SelectedIndex < 0) label.SelectedIndex = 1;
                classesRead = true;
                if (info.Names.Length == 0)
                {
                    classStatus.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                    classStatus.Text = T("未知标签类别。此权重没有可用的类名，只能选择「所有类别」。",
                        "Unknown label classes. These weights have no usable class names. Select All classes.");
                    return;
                }
                classStatus.Text = T($"权重内有 {info.Names.Length} 个类别。", $"The weights contain {info.Names.Length} classes.");
                if (info.Dataset is { } dataset)
                    classStatus.Text += T($" 训练数据：{dataset}。", $" Training data: {dataset}.");
                if (info.Names.Length == 80 && string.Equals(info.Dataset, "coco.yaml", StringComparison.OrdinalIgnoreCase))
                    classStatus.Text += T("\n如需识别自己训练的类别，请返回「图片识别」，从训练历史选择模型，或导入训练结果中的 best.pt。",
                        "\nFor your own trained classes, return to Image prediction and choose a model from history or browse for the run’s best.pt.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception failure)
            {
                if (!cancellation.IsCancellationRequested)
                {
                    classStatus.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                    classStatus.Text = T($"读取模型类别失败。{failure.Message}",
                        $"Could not read model classes. {failure.Message}");
                    retryClasses.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                classLoad = null;
            }
        }
        Loaded += async (_, _) => await LoadClassesAsync();
        retryClasses.Click += async (_, _) => await LoadClassesAsync();
        actions.SelectionChanged += async (_, _) =>
        {
            error.Text = "";
            RefreshRule();
            if (actions.SelectedValue is not LiveAction.None) await LoadClassesAsync();
        };
        Closed += (_, _) => classLoad?.Cancel();
        label.SelectionChanged += (_, _) => error.Text = "";
        timing.SelectionChanged += (_, _) => RefreshRule();
        RefreshRule();

        var hint = new TextBlock
        {
            Text = T("开始后只识别窗口露出的部分。自动点击和按键仅在目标窗口处于前台时执行。按 Ctrl+Alt+F12 可停止。",
                "Prediction uses the visible area. Clicks and keystrokes require the target in the foreground. Press Ctrl+Alt+F12 to stop."),
            Margin = new Thickness(0, 2, 0, 8)
        };
        hint.SetResourceReference(StyleProperty, "Hint");
        panel.Children.Add(hint);
        error.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        panel.Children.Add(error);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        footer.Children.Add(new Button { Content = T("取消", "Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var start = new Button { Content = T("开始", "Start"), IsDefault = true };
        start.SetResourceReference(StyleProperty, "PrimaryButton");
        start.Click += (_, _) => Confirm();
        footer.Children.Add(start);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    private void RefreshWindows()
    {
        var previous = windows.SelectedItem as LiveWindow;
        var available = LiveWindow.List();
        var selected = previous is null ? null : available.FirstOrDefault(previous.SameWindow);
        SetWindowChoices(available, selected ?? (available.Count == 1 ? available[0] : null));
    }

    private void SetWindowChoices(IReadOnlyList<LiveWindow> available, LiveWindow? selected)
    {
        refreshingWindows = true;
        try
        {
            windows.ItemsSource = available;
            windows.SelectedItem = selected;
        }
        finally { refreshingWindows = false; }
        UpdateRegionTarget();
    }

    private void Confirm()
    {
        if (windows.SelectedItem is not LiveWindow { IsAvailable: true } window)
        {
            error.Text = T("请选择仍在运行的目标窗口。", "Choose a running target window.");
            return;
        }
        if (!TryReadConfidence(out double minimum))
        {
            error.Text = T("置信度必须在 0 到 1 之间（含 0 和 1）。", "Enter a confidence from 0 through 1.");
            confidence.Focus();
            return;
        }
        var action = (LiveAction)actions.SelectedValue;
        var selectedClass = label.SelectedItem as TriggerClassOption;
        if (action != LiveAction.None && selectedClass is null)
        {
            error.Text = classLoad is not null ? T("请等待模型类别读取完成。", "Wait for the model classes to load.") :
                T("请选择一个标签类别，或选择「所有类别」。", "Choose a label class or select All classes.");
            return;
        }
        LiveKeyBinding binding = default;
        if (action == LiveAction.KeyPress && !keys.TryGetBinding(out binding, out string conflict))
        {
            error.Text = conflict;
            return;
        }
        int? repeat = null;
        if (action != LiveAction.None && timing.SelectedIndex == 1)
        {
            if (!int.TryParse(interval.Text, out int milliseconds) || milliseconds is < 200 or > 10000)
            {
                error.Text = T("重复间隔应在 200 到 10000 毫秒之间。", "Enter a repeat interval between 200 and 10000 ms.");
                return;
            }
            repeat = milliseconds;
        }
        Options = new LiveOptions(window, selectedRegion, minimum, action,
            action == LiveAction.None ? null : selectedClass?.Name, binding, repeat)
        {
            AvoidMouseConflicts = action is (LiveAction.LeftClick or LiveAction.RightClick) && avoidMouseConflicts.IsChecked == true
        };
        DialogResult = true;
    }

    private bool TryReadConfidence(out double value) =>
        (double.TryParse(confidence.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
         double.TryParse(confidence.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
        value is >= 0 and <= 1;

    private static FrameworkElement Field(Panel parent, string title, FrameworkElement control)
    {
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        row.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        AutomationProperties.SetName(control, title);
        row.Children.Add(control);
        parent.Children.Add(row);
        return row;
    }
}
