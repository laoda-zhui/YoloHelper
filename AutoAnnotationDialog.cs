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
    private readonly Button start = new() { Content = "生成候选", IsDefault = true };
    private string? localModel;

    public string? Prompt { get; private set; }
    public string? Model { get; private set; }
    public string? RegionLabel { get; private set; }
    public double Confidence { get; private set; }
    public string ModeName => CurrentMode.ToString();

    public AutoAnnotationDialog(AnnotationProject project, IReadOnlyList<TrainingRun> runs, string? previousPrompt,
        string? previousModel, string? previousMode)
    {
        Title = "自动标注当前图片";
        Width = 495;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(18) };
        Content = panel;
        var sources = new List<Mode>();
        if (project.Task is YoloTask.Detect or YoloTask.Segment) sources.Add(new Mode(Source.Prompt, "输入提示词找目标"));
        if (project.Task == YoloTask.Segment) sources.Add(new Mode(Source.Region, "框选一个目标生成轮廓"));
        sources.Add(new Mode(Source.Model, "使用已训练的 YOLO 模型"));
        modes.ItemsSource = sources;
        AddField(panel, "标注方式", modes);

        panel.Children.Add(promptFields);
        prompt.Text = previousPrompt ?? "";
        AddField(promptFields, "类别提示词", prompt);
        AddHint(promptFields, "建议提示词用英文。多类用逗号分隔，如「人=person, 自行车=bicycle」。首次需联网下载约 640–680 MiB，之后可离线使用。");

        panel.Children.Add(regionFields);
        regionLabel.Text = project.Categories.FirstOrDefault()?.Name ?? "";
        AddField(regionFields, "目标类别", regionLabel);
        AddHint(regionFields, "在画布上将单个目标框住，自动生成可调整的多边形。首次需联网下载约 40 MiB。");

        panel.Children.Add(modelFields);
        history.ItemsSource = runs;
        var priorRun = runs.FirstOrDefault(run => run.WeightPath == previousModel);
        if (priorRun is null && File.Exists(previousModel)) localModel = previousModel;
        history.SelectedItem = priorRun ?? (localModel is null ? runs.FirstOrDefault() : null);
        AddField(modelFields, "当前任务的训练历史", history);
        var browse = new Button { Content = "选择本地 .pt", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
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
        AddField(thresholdFields, "最低置信度（0.01–0.99）", confidence);
        AddHint(panel, "结果先以候选形式显示。可取消勾选个别结果，再应用到当前图片。");
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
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
        start.Content = CurrentMode == Source.Region ? "开始框选" : "生成候选";
        error.Text = "";
    }

    private void ChooseModel()
    {
        var dialog = new OpenFileDialog { Title = "选择与当前任务匹配的权重", Filter = "Ultralytics 权重 (*.pt)|*.pt" };
        if (dialog.ShowDialog(this) != true) return;
        history.SelectedIndex = -1;
        localModel = dialog.FileName;
        UpdateModelHint();
    }

    private void UpdateModelHint() => fileHint.Text = localModel ??
        (history.Items.Count == 0 ? "暂无此任务的训练历史。可以选择同任务的本地权重。" : "也可从上方训练历史选择。");

    private void Accept()
    {
        Prompt = Model = RegionLabel = null;
        if (CurrentMode == Source.Region)
        {
            RegionLabel = regionLabel.Text.Trim();
            if (RegionLabel.Length == 0 || RegionLabel.Any(char.IsControl)) { error.Text = "请输入有效的目标类别。"; return; }
            DialogResult = true;
            return;
        }
        if (!double.TryParse(confidence.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold) ||
            !double.IsFinite(threshold) || threshold < 0.01 || threshold > 0.99)
        {
            error.Text = "请输入 0.01–0.99 之间的数字。";
            return;
        }
        Confidence = threshold;
        if (CurrentMode == Source.Prompt)
        {
            var entries = prompt.Text.Split([',', '，', '\r', '\n', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (entries.Length is < 1 or > 12 || entries.Any(entry => entry.Split('=').Any(part => part.Trim().Length == 0) || entry.Count(ch => ch == '=') > 1))
            {
                error.Text = "请填写 1–12 个提示词，用逗号分隔。映射格式为「类别=英文提示词」。";
                return;
            }
            Prompt = string.Join(',', entries);
        }
        else
        {
            Model = localModel ?? (history.SelectedItem as TrainingRun)?.WeightPath;
            if (!File.Exists(Model)) { error.Text = "请从历史选择仍存在的模型，或选择本地 .pt 文件。"; return; }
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
