using System.Windows;
using System.Windows.Controls;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class ProjectDialog : Window
{
    private readonly TextBox name = new();
    private readonly ComboBox task = new() { DisplayMemberPath = nameof(TaskOption.Name) };
    private readonly ComboBox template = new() { ItemsSource = new[] { "人体 17 点", "自定义关键点" }, SelectedIndex = 0 };
    private readonly TextBox points = new() { AcceptsReturn = true, Height = 88, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock taskSummary = new() { Margin = new Thickness(0, 0, 0, 14) };
    private readonly StackPanel poseSettings = new();
    private readonly StackPanel customPoints = new();
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Firebrick };

    public string ProjectName => name.Text.Trim();
    public YoloTask Task => (task.SelectedItem as TaskOption)?.Task ?? YoloTask.Detect;
    public string[]? Keypoints { get; private set; }

    public ProjectDialog()
    {
        Title = "新建标注项目";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = panel;
        AddField(panel, "项目名称", name);
        taskSummary.SetResourceReference(StyleProperty, "Hint");
        panel.Children.Add(taskSummary);

        var advancedFields = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(new Expander { Header = "高级设置", Content = advancedFields });
        AddField(advancedFields, "标注任务", task);
        var taskHint = new TextBlock
        {
            Text = "任务决定导出和训练的标签格式，项目创建后固定。",
            Margin = new Thickness(0, 0, 0, 12),
        };
        taskHint.SetResourceReference(StyleProperty, "Hint");
        advancedFields.Children.Add(taskHint);
        advancedFields.Children.Add(poseSettings);
        AddField(poseSettings, "关键点模板", template);
        poseSettings.Children.Add(customPoints);
        AddField(customPoints, "按固定顺序填写点名，每行一个", points);
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var create = new Button { Content = "创建", IsDefault = true };
        create.SetResourceReference(StyleProperty, "PrimaryButton");
        create.Click += (_, _) => Accept();
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        panel.Children.Add(buttons);

        task.SelectionChanged += (_, _) => Refresh();
        template.SelectionChanged += (_, _) => Refresh();
        task.ItemsSource = Enum.GetValues<YoloTask>().Select(item => new TaskOption(item, TrainingRun.TaskName(item)));
        task.SelectedItem = task.Items.OfType<TaskOption>().First(option => option.Task == YoloTask.Detect);
        Loaded += (_, _) => name.Focus();
    }

    private void Refresh()
    {
        taskSummary.Text = Task switch
        {
            YoloTask.Segment => "实例分割 · 沿物体边缘画轮廓。",
            YoloTask.Pose => "关键点 · 标出关节或其他指定位置。",
            YoloTask.Obb => "旋转框 · 沿物体的方向画框。",
            _ => "矩形框标注 · 适合入门，拖一个框即可圈出目标。",
        };
        poseSettings.Visibility = Task == YoloTask.Pose ? Visibility.Visible : Visibility.Collapsed;
        customPoints.Visibility = template.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Accept()
    {
        Keypoints = Task == YoloTask.Pose && template.SelectedIndex == 1
            ? points.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : null;
        if (ProjectName.Length == 0 || ProjectName.Any(char.IsControl))
        {
            error.Text = "请输入有效的项目名称。";
            name.Focus();
            return;
        }
        if (Keypoints is { Length: 0 } || (Keypoints is not null && (Keypoints.Any(point => point.Any(char.IsControl)) ||
            Keypoints.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Keypoints.Length)))
        {
            error.Text = "请输入至少一个关键点名称，每行一个，名称不能重复。";
            points.Focus();
            return;
        }
        DialogResult = true;
    }

    private static void AddField(Panel panel, string label, Control field)
    {
        panel.Children.Add(new Label { Content = label, Target = field, Padding = new Thickness(0, 0, 0, 4) });
        field.Margin = new Thickness(0, 0, 0, 9);
        panel.Children.Add(field);
    }

    private sealed record TaskOption(YoloTask Task, string Name);
}
