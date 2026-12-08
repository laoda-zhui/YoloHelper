using System.Windows;
using System.Windows.Controls;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class ProjectDialog : DialogWindow
{
    private readonly TextBox name = new();
    private readonly ComboBox task = new() { DisplayMemberPath = nameof(TaskOption.Name) };
    private readonly ComboBox template = new() { ItemsSource = new[] { T("人体 17 点", "Human pose (17 keypoints)"), T("自定义关键点", "Custom keypoints") }, SelectedIndex = 0 };
    private readonly TextBox points = new() { AcceptsReturn = true, Height = 88, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock taskSummary = new() { Margin = new Thickness(0, 0, 0, 14) };
    private readonly StackPanel poseSettings = new();
    private readonly StackPanel customPoints = new();
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };

    public string ProjectName => name.Text.Trim();
    public YoloTask Task => (task.SelectedItem as TaskOption)?.Task ?? YoloTask.Detect;
    public string[]? Keypoints { get; private set; }

    public ProjectDialog()
    {
        Title = T("新建标注项目", "New annotation project");
        Width = 470;
        SizeToContent = SizeToContent.Height;
        var layout = new DockPanel { Margin = new Thickness(22) };
        Content = layout;
        var panel = new StackPanel();
        AddField(panel, T("项目名称", "Project name"), name);
        taskSummary.SetResourceReference(StyleProperty, "Hint");
        panel.Children.Add(taskSummary);

        var advancedFields = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(new Expander { Header = T("高级设置", "Advanced settings"), Content = advancedFields });
        AddField(advancedFields, T("标注任务", "Annotation task"), task);
        var taskHint = new TextBlock
        {
            Text = T("任务决定导出和训练的标签格式，项目创建后固定。", "The task determines the export and training format and is fixed when the project is created."),
            Margin = new Thickness(0, 0, 0, 12),
        };
        taskHint.SetResourceReference(StyleProperty, "Hint");
        advancedFields.Children.Add(taskHint);
        advancedFields.Children.Add(poseSettings);
        AddField(poseSettings, T("关键点模板", "Keypoint template"), template);
        poseSettings.Children.Add(customPoints);
        AddField(customPoints, T("按固定顺序填写点名，每行一个", "Enter one keypoint name per line in the required order"), points);
        error.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = T("取消", "Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var create = new Button { Content = T("创建", "Create"), IsDefault = true };
        create.SetResourceReference(StyleProperty, "PrimaryButton");
        create.Click += (_, _) => Accept();
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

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
            YoloTask.Segment => T("实例分割 · 沿物体边缘画轮廓。", "Instance segmentation · Trace the outline of each object."),
            YoloTask.Pose => T("关键点 · 标出关节或其他指定位置。", "Keypoints · Mark joints or other specific locations."),
            YoloTask.Obb => T("旋转框 · 沿物体的方向画框。", "Rotated boxes · Draw boxes aligned with the objects."),
            _ => T("矩形框标注 · 适合入门，拖一个框即可圈出目标。", "Bounding boxes · Drag a rectangle around each object."),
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
            error.Text = T("请输入有效的项目名称。", "Enter a valid project name.");
            name.Focus();
            return;
        }
        if (Keypoints is { Length: 0 } || (Keypoints is not null && (Keypoints.Any(point => point.Any(char.IsControl)) ||
            Keypoints.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Keypoints.Length)))
        {
            error.Text = T("请输入至少一个关键点名称，每行一个，名称不能重复。", "Enter at least one unique keypoint name, one per line.");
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
