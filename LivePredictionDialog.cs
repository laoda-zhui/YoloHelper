using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed record LiveOptions(LiveWindow Window, double Confidence, LiveAction Action, string Label, Key Key, int? RepeatMilliseconds);

internal sealed class LivePredictionDialog : Window
{
    private readonly ComboBox windows = new() { DisplayMemberPath = nameof(LiveWindow.Title) };
    private readonly TextBox confidence = new() { Text = 0.4.ToString(CultureInfo.CurrentCulture) };
    private readonly ComboBox actions = new() { DisplayMemberPath = "Value", SelectedValuePath = "Key" };
    private readonly TextBox label = new();
    private readonly ComboBox keys = new() { ItemsSource = Enum.GetValues<Key>().Distinct().Where(LiveWindow.SupportsKey).ToArray(), SelectedItem = Key.Space };
    private readonly ComboBox timing = new() { ItemsSource = new[] { T("出现时执行一次", "Once per appearance"), T("持续出现时重复", "Repeat while detected") }, SelectedIndex = 0 };
    private readonly TextBox interval = new() { Text = "750" };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    public LiveOptions? Options { get; private set; }

    public LivePredictionDialog()
    {
        Title = T("窗口实时识别", "Live window prediction");
        Icon = Application.Current.MainWindow?.Icon;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 12;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Canvas");
        var panel = new StackPanel { Margin = new Thickness(18) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var refresh = new Button { Content = T("刷新", "Refresh"), Margin = new Thickness(8, 0, 0, 0) };
        var targetRow = new DockPanel();
        DockPanel.SetDock(refresh, Dock.Right);
        targetRow.Children.Add(refresh);
        targetRow.Children.Add(windows);
        Field(panel, T("目标窗口", "Target window"), targetRow);
        AutomationProperties.SetName(windows, T("目标窗口", "Target window"));
        refresh.Click += (_, _) => RefreshWindows();
        RefreshWindows();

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
            [LiveAction.KeyPress] = T("按指定键", "Press a key")
        };
        actions.SelectedValue = LiveAction.None;
        Field(panel, T("检测后动作", "Detection action"), actions);
        var rule = new StackPanel();
        panel.Children.Add(rule);
        Field(rule, T("类别名称（与模型标签一致）", "Class name (as shown by the model)"), label);
        var keyRow = Field(rule, T("按键", "Key"), keys);
        Field(rule, T("触发方式", "Trigger"), timing);
        var intervalRow = Field(rule, T("重复间隔（毫秒，200–10000）", "Repeat interval (ms, 200–10000)"), interval);
        void RefreshRule()
        {
            rule.Visibility = actions.SelectedValue is LiveAction.None ? Visibility.Collapsed : Visibility.Visible;
            keyRow.Visibility = actions.SelectedValue is LiveAction.KeyPress ? Visibility.Visible : Visibility.Collapsed;
            intervalRow.Visibility = timing.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        actions.SelectionChanged += (_, _) => RefreshRule();
        timing.SelectionChanged += (_, _) => RefreshRule();
        RefreshRule();

        var hint = new TextBlock
        {
            Text = T("开始后切换到目标窗口。动作只在目标窗口处于前台且可见时执行。按 Ctrl+Alt+F12 可停止。",
                "Switch to the target after starting. Actions run while that window is visible and in the foreground. Press Ctrl+Alt+F12 to stop."),
            Margin = new Thickness(0, 2, 0, 8)
        };
        hint.SetResourceReference(StyleProperty, "Hint");
        panel.Children.Add(hint);
        error.Foreground = System.Windows.Media.Brushes.Firebrick;
        panel.Children.Add(error);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(new Button { Content = T("取消", "Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var start = new Button { Content = T("开始", "Start"), IsDefault = true };
        start.SetResourceReference(StyleProperty, "PrimaryButton");
        start.Click += (_, _) => Confirm();
        footer.Children.Add(start);
        panel.Children.Add(footer);
    }

    private void RefreshWindows()
    {
        windows.ItemsSource = LiveWindow.List();
        windows.SelectedIndex = windows.Items.Count == 1 ? 0 : -1;
        error.Text = windows.Items.Count == 0 ? T("未找到可选窗口。打开目标程序后点击刷新。", "No windows found. Open the target app and select Refresh.") : "";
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
        string className = label.Text.Trim();
        if (action != LiveAction.None && className.Length == 0)
        {
            error.Text = T("请输入触发动作的模型类别名称。", "Enter the model class name that triggers the action.");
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
        Options = new LiveOptions(window, minimum, action, className, keys.SelectedItem is Key key ? key : Key.Space, repeat);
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
