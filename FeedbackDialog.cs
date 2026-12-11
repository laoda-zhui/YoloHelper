using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class FeedbackDialog : DialogWindow
{
    private const string TencentFeedbackForm = "https://wj.qq.com/s2/29033510/x1u9/";
    private const string GitHubNewIssue = "https://github.com/laoda-zhui/YoloHelper/issues/new";
    private readonly ComboBox feedbackType = new();
    private readonly ComboBox module = new();
    private readonly TextBox description = new();
    private readonly TextBox preview = new();
    private readonly CheckBox includeLog = new();
    private readonly TextBlock status = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock copied = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly Border copiedToast;
    private readonly DispatcherTimer copiedTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly string? deploymentLog;

    public FeedbackDialog(string? deploymentLog = null, string? currentModule = null)
    {
        this.deploymentLog = deploymentLog;
        Title = T("反馈与建议", "Feedback & suggestions");
        Width = Math.Min(610, SystemParameters.WorkArea.Width);
        SizeToContent = SizeToContent.Height;

        var root = new Grid();
        Content = root;
        var layout = new DockPanel { Margin = new Thickness(22) };
        root.Children.Add(layout);
        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        status.SetResourceReference(StyleProperty, "Hint");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        footer.Children.Add(actions);
        var close = new Button { Content = T("关闭", "Close"), IsCancel = true };
        var copy = new Button { Content = T("复制草稿", "Copy draft"), Margin = new Thickness(8, 0, 0, 0) };
        var github = new Button { Content = T("复制并打开 GitHub", "Copy and open GitHub"), Margin = new Thickness(8, 0, 0, 0) };
        var form = new Button { Content = T("复制并打开腾讯问卷", "Copy and open Tencent form"), Margin = new Thickness(8, 0, 0, 0) };
        form.SetResourceReference(StyleProperty, "PrimaryButton");
        copy.Click += (_, _) => CopyDraft();
        github.Click += (_, _) => CopyDraft(GitHubNewIssue);
        form.Click += (_, _) => CopyDraft(TencentFeedbackForm);
        actions.Children.Add(close);
        actions.Children.Add(copy);
        actions.Children.Add(github);
        actions.Children.Add(form);

        var body = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var fields = new UniformGrid { Columns = 2 };
        body.Children.Add(fields);
        var typeField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var moduleField = new StackPanel();
        fields.Children.Add(typeField);
        fields.Children.Add(moduleField);
        typeField.Children.Add(Label(T("反馈类型", "Feedback type"), feedbackType));
        typeField.Children.Add(feedbackType);
        moduleField.Children.Add(Label(T("模块", "Module"), module));
        moduleField.Children.Add(module);
        feedbackType.ItemsSource = new[] { T("遇到问题", "Problem"), T("功能建议", "Feature suggestion") };
        feedbackType.SelectedIndex = 0;
        var modules = new[] { T("其他", "Other"), T("环境部署", "Environment setup"), T("项目", "Projects"),
            T("数据标注", "Annotation"), T("训练模型", "Model training"), T("图片识别", "Image prediction"), T("设置", "Settings") };
        module.ItemsSource = modules;
        var selectedModule = deploymentLog is not null ? modules[1] : currentModule;
        module.SelectedItem = modules.FirstOrDefault(name => name == selectedModule) ?? modules[0];

        description.AcceptsReturn = true;
        description.MaxLength = 4_000;
        AddTextBox(T("描述发生了什么，或希望增加什么功能", "Describe what happened or what you want to add"), description, 92);
        if (!string.IsNullOrWhiteSpace(deploymentLog))
        {
            includeLog.Content = T("在草稿中附带最近的部署日志", "Include recent setup log in the draft");
            includeLog.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(includeLog);
        }

        var privacy = new TextBlock
        {
            Text = T("请先检查草稿，再粘贴到浏览器的反馈内容栏。提交前请移除本地路径、账号和令牌等私人信息。GitHub 上的反馈会公开。",
                "Review your draft, then paste it into the feedback field in your browser. Remove private information such as local paths, account details, and tokens before submitting. GitHub issues are public."),
            Margin = new Thickness(0, 10, 0, 0)
        };
        privacy.SetResourceReference(StyleProperty, "Hint");
        body.Children.Add(privacy);
        preview.IsReadOnly = true;
        AddTextBox(T("草稿预览", "Draft preview"), preview, 147);

        copiedToast = new Border
        {
            Child = copied,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 350,
            IsHitTestVisible = false,
            Padding = new Thickness(12, 9, 12, 9),
            Visibility = Visibility.Collapsed,
        };
        copiedToast.SetResourceReference(StyleProperty, "Card");
        copiedToast.SetResourceReference(Border.BackgroundProperty, "AccentSurface");
        copied.SetResourceReference(ForegroundProperty, "Ink");
        AutomationProperties.SetLiveSetting(copied, AutomationLiveSetting.Polite);
        root.Children.Add(copiedToast);
        copiedTimer.Tick += (_, _) =>
        {
            copiedTimer.Stop();
            copiedToast.Visibility = Visibility.Collapsed;
        };
        Closed += (_, _) => copiedTimer.Stop();

        description.TextChanged += (_, _) => RefreshDraft();
        feedbackType.SelectionChanged += (_, _) => RefreshDraft();
        module.SelectionChanged += (_, _) => RefreshDraft();
        includeLog.Checked += (_, _) => RefreshDraft();
        includeLog.Unchecked += (_, _) => RefreshDraft();
        Loaded += (_, _) => description.Focus();
        RefreshDraft();

        void AddTextBox(string label, TextBox field, double height)
        {
            var title = Label(label, field);
            title.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(title);
            field.Height = height;
            field.TextWrapping = TextWrapping.Wrap;
            field.VerticalContentAlignment = VerticalAlignment.Top;
            field.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            body.Children.Add(field);
        }

        void RefreshDraft()
        {
            preview.Text = BuildDraft(includeLog.IsChecked == true);
            copy.IsEnabled = github.IsEnabled = form.IsEnabled = !string.IsNullOrWhiteSpace(description.Text);
            status.Text = "";
        }
    }

    private static Label Label(string text, Control field)
    {
        AutomationProperties.SetName(field, text);
        return new Label { Content = text, Target = field, Padding = new Thickness(0, 0, 0, 4) };
    }

    private string BuildDraft(bool includeLog)
    {
        var windows = Environment.OSVersion.Version;
        var draft = $"{T("反馈类型", "Feedback type")}: {feedbackType.SelectedItem}\n" +
            $"{T("模块", "Module")}: {module.SelectedItem}\n" +
            $"YoloHelper: v{UpdateService.CurrentVersion}\nWindows: {windows.ToString(3)}\n\n{description.Text.Trim()}";
        if (includeLog && !string.IsNullOrWhiteSpace(deploymentLog))
        {
            var log = deploymentLog.Trim();
            if (log.Length > 12_000)
                log = T("[仅保留日志末尾]", "[Only the end of the log is included]") + "\n" + log[^12_000..];
            draft += $"\n\n{T("部署日志", "Setup log")}\n\n{log}";
        }
        return draft;
    }

    private void CopyDraft(string? browserUrl = null)
    {
        try { Clipboard.SetText(preview.Text); }
        catch (ExternalException)
        {
            status.Text = T("剪贴板暂不可用，可以在预览中手动复制。", "Clipboard unavailable. You can copy the text from the preview.");
            return;
        }
        status.Text = "";
        copied.Text = T("草稿已复制", "Draft copied");
        copiedToast.Visibility = Visibility.Visible;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(copied)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        copiedTimer.Stop();
        copiedTimer.Start();
        if (browserUrl is null) return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(browserUrl) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            status.Text = T("草稿已复制，无法打开浏览器。", "Draft copied. Could not open your browser.");
        }
    }
}
