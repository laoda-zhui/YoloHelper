using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class AutoAnnotationDialog : Window
{
    private enum Source { Prompt, Model, Region }
    private sealed record Mode(Source Kind, string Title);

    private readonly ComboBox modes = new() { DisplayMemberPath = "Title" };
    private readonly ComboBox history = new() { DisplayMemberPath = nameof(TrainingRun.DisplayName) };
    private readonly TextBox prompt = new() { MaxLength = 600 };
    private readonly TextBox regionLabel = new() { MaxLength = 80 };
    private readonly TextBox confidence = new() { Text = "0.25", Width = 78, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock fileHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
    private readonly StackPanel promptFields = new();
    private readonly StackPanel modelFields = new();
    private readonly StackPanel regionFields = new();
    private readonly StackPanel thresholdFields = new();
    private readonly Button start = new() { Content = T("生成候选", "Suggest labels"), IsDefault = true };
    private string? localModel;

    public string? Prompt { get; private set; }
    public string? Model { get; private set; }
    public string? RegionLabel { get; private set; }
    public double Confidence { get; private set; }
    public string ModeName => CurrentMode.ToString();

    public AutoAnnotationDialog(AnnotationProject project, IReadOnlyList<TrainingRun> runs, string? previousPrompt,
        string? previousModel, string? previousMode)
    {
        Title = T("自动标注当前图片", "Auto-label current image");
        Width = 495;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(18) };
        Content = panel;
        var sources = new List<Mode>();
        if (project.Task is YoloTask.Detect or YoloTask.Segment)
            sources.Add(new Mode(Source.Prompt, T("输入提示词找目标", "Find objects from text prompts")));
        if (project.Task == YoloTask.Segment)
            sources.Add(new Mode(Source.Region, T("框选一个目标生成轮廓", "Outline an object inside a box")));
        sources.Add(new Mode(Source.Model, T("使用已训练的 YOLO 模型", "Use a trained YOLO model")));
        modes.ItemsSource = sources;
        AddField(panel, T("标注方式", "Labeling method"), modes);

        panel.Children.Add(promptFields);
        prompt.Text = previousPrompt ?? "";
        AddField(promptFields, T("类别提示词", "Class prompts"), prompt);
        AddHint(promptFields, T("建议提示词用英文。多类用逗号分隔，如「人=person, 自行车=bicycle」。首次需联网下载约 640–680 MiB，之后可离线使用。",
            "Use English prompts and separate classes with commas, such as rider=person, bike=bicycle. First use downloads about 640–680 MiB. It works offline after that."));

        panel.Children.Add(regionFields);
        regionLabel.Text = project.Categories.FirstOrDefault()?.Name ?? "";
        AddField(regionFields, T("目标类别", "Object class"), regionLabel);
        AddHint(regionFields, T("在画布上将单个目标框住，自动生成可调整的多边形。首次需联网下载约 40 MiB。",
            "Draw a box around one object on the canvas to get an editable polygon. First use downloads about 40 MiB."));

        panel.Children.Add(modelFields);
        history.ItemsSource = runs;
        var priorRun = runs.FirstOrDefault(run => run.WeightPath == previousModel);
        if (priorRun is null && File.Exists(previousModel)) localModel = previousModel;
        history.SelectedItem = priorRun ?? (localModel is null ? runs.FirstOrDefault() : null);
        AddField(modelFields, T("当前任务的训练历史", "Training history for this task"), history);
        var browse = new Button { Content = T("选择本地 .pt", "Choose local .pt"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
        browse.Click += (_, _) => ChooseModel();
        modelFields.Children.Add(browse);
        modelFields.Children.Add(fileHint);
        history.SelectionChanged += (_, _) =>
        {
            if (history.SelectedItem is not null) localModel = null;
            UpdateModelHint();
        };
        UpdateModelHint();

        panel.Children.Add(thresholdFields);
        AddField(thresholdFields, T("最低置信度（0.01–0.99）", "Minimum confidence (0.01–0.99)"), confidence);
        AddHint(panel, T("结果先以候选形式显示。可取消勾选个别结果，再应用到当前图片。",
            "Review the suggestions and clear any you want to skip before applying them to this image."));
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(new Button { Content = T("取消", "Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        start.SetResourceReference(StyleProperty, "PrimaryButton");
        start.Click += (_, _) => Accept();
        buttons.Children.Add(start);
        panel.Children.Add(buttons);

        modes.SelectionChanged += (_, _) => RefreshMode();
        modes.SelectedItem = sources.FirstOrDefault(mode => mode.Kind.ToString() == previousMode) ?? sources[0];
        Loaded += (_, _) => { if (CurrentMode == Source.Prompt) prompt.Focus(); else modes.Focus(); };
    }

    private Source CurrentMode => ((Mode)modes.SelectedItem).Kind;

    private void RefreshMode()
    {
        promptFields.Visibility = CurrentMode == Source.Prompt ? Visibility.Visible : Visibility.Collapsed;
        modelFields.Visibility = CurrentMode == Source.Model ? Visibility.Visible : Visibility.Collapsed;
        regionFields.Visibility = CurrentMode == Source.Region ? Visibility.Visible : Visibility.Collapsed;
        thresholdFields.Visibility = CurrentMode == Source.Region ? Visibility.Collapsed : Visibility.Visible;
        start.Content = CurrentMode == Source.Region ? T("开始框选", "Draw selection box") : T("生成候选", "Suggest labels");
        error.Text = "";
    }

    private void ChooseModel()
    {
        var dialog = new OpenFileDialog
        {
            Title = T("选择与当前任务匹配的权重", "Choose model weights for this task"),
            Filter = T("Ultralytics 权重 (*.pt)|*.pt", "Ultralytics weights (*.pt)|*.pt")
        };
        if (dialog.ShowDialog(this) != true) return;
        history.SelectedIndex = -1;
        localModel = dialog.FileName;
        UpdateModelHint();
    }

    private void UpdateModelHint() => fileHint.Text = localModel ??
        (history.Items.Count == 0 ? T("暂无此任务的训练历史。可以选择同任务的本地权重。",
            "No training history for this task. Choose local weights for the same task.") :
            T("也可从上方训练历史选择。", "You can also choose a model from the training history above."));

    private void Accept()
    {
        Prompt = Model = RegionLabel = null;
        if (CurrentMode == Source.Region)
        {
            RegionLabel = regionLabel.Text.Trim();
            if (RegionLabel.Length == 0 || RegionLabel.Any(char.IsControl))
            {
                error.Text = T("请输入有效的目标类别。", "Enter a valid object class.");
                return;
            }
            DialogResult = true;
            return;
        }
        if (!double.TryParse(confidence.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold) ||
            !double.IsFinite(threshold) || threshold < 0.01 || threshold > 0.99)
        {
            error.Text = T("请输入 0.01–0.99 之间的数字。", "Enter a number between 0.01 and 0.99.");
            return;
        }
        Confidence = threshold;
        if (CurrentMode == Source.Prompt)
        {
            var entries = prompt.Text.Split([',', '，', '\r', '\n', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (entries.Length is < 1 or > 12 || entries.Any(entry => entry.Split('=').Any(part => part.Trim().Length == 0) || entry.Count(ch => ch == '=') > 1))
            {
                error.Text = T("请填写 1–12 个提示词，用逗号分隔。映射格式为「类别=英文提示词」。",
                    "Enter 1–12 prompts separated by commas. Use class=English prompt to assign a class name.");
                return;
            }
            Prompt = string.Join(',', entries);
        }
        else
        {
            Model = localModel ?? (history.SelectedItem as TrainingRun)?.WeightPath;
            if (!File.Exists(Model))
            {
                error.Text = T("请从历史选择仍存在的模型，或选择本地 .pt 文件。",
                    "Choose an available model from training history or select a local .pt file.");
                return;
            }
        }
        DialogResult = true;
    }

    private static void AddField(Panel panel, string label, Control field)
    {
        panel.Children.Add(new Label { Content = label, Target = field, Padding = new Thickness(0, 0, 0, 4) });
        field.Margin = new Thickness(0, 0, 0, 9);
        panel.Children.Add(field);
    }

    private static void AddHint(Panel panel, string text)
    {
        var hint = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 10) };
        hint.SetResourceReference(StyleProperty, "Hint");
        panel.Children.Add(hint);
    }
}
