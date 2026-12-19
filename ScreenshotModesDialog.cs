using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class ScreenshotModesDialog : DialogWindow
{
    private sealed record ModifierOption(ModifierKeys Flags, string Label);
    private sealed record KeyOption(Key Key, string Label);

    private static readonly ModifierOption[] Modifiers =
    [
        new(ModifierKeys.None, T("无修饰键", "No modifier")),
        new(ModifierKeys.Control, "Ctrl"),
        new(ModifierKeys.Alt, "Alt"),
        new(ModifierKeys.Shift, "Shift"),
        new(ModifierKeys.Control | ModifierKeys.Alt, "Ctrl+Alt"),
        new(ModifierKeys.Control | ModifierKeys.Shift, "Ctrl+Shift"),
        new(ModifierKeys.Alt | ModifierKeys.Shift, "Alt+Shift"),
        new(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, "Ctrl+Alt+Shift")
    ];

    private static readonly KeyOption[] Keys = Enum.GetValues<Key>()
        .Where(key => key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F11)
        .Select(key => new KeyOption(key, key is >= Key.D0 and <= Key.D9 ? key.ToString()[1..] : key.ToString())).ToArray();

    private readonly TextBlock captureStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    internal void SetCaptureStatus(string text) => captureStatus.Text = text;

    public ScreenshotModesDialog(HotkeyBinding region, HotkeyBinding fullScreen, Func<ScreenshotMode, HotkeyBinding, bool> register,
        bool regionRegistered, bool fullScreenRegistered)
    {
        Title = T("截图快捷键", "Screenshot shortcuts");
        Width = 490;
        SizeToContent = SizeToContent.Height;
        var layout = new DockPanel { Margin = new Thickness(22) };
        Content = layout;
        var content = new StackPanel();
        AddMode(content, ScreenshotMode.FullScreen, T("快速全屏截图", "Full-screen capture"), T("立即截取鼠标所在的屏幕。", "Capture the whole screen under the pointer."), fullScreen, register, fullScreenRegistered);
        AddMode(content, ScreenshotMode.Region, T("指定区域截图", "Region capture"), T("在鼠标所在的屏幕上拖选截图区域。", "Drag to capture a region on the screen under the pointer."), region, register, regionRegistered);
        var hint = new TextBlock { Text = T("字母和数字需搭配修饰键。F1–F11 可单独使用。", "Letters and numbers need a modifier. F1–F11 can be used on their own.") };
        hint.SetResourceReference(StyleProperty, "Hint");
        content.Children.Add(hint);
        captureStatus.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        SetCaptureStatus(T("可直接按已生效的快捷键，截图将加入当前项目。", "Try an active shortcut here. Captures are added to the current project."));
        content.Children.Add(captureStatus);
        var close = new Button { Content = T("关闭", "Close"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        close.SetResourceReference(StyleProperty, "PrimaryButton");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        layout.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    private static void AddMode(Panel layout, ScreenshotMode mode, string title, string detail, HotkeyBinding current,
        Func<ScreenshotMode, HotkeyBinding, bool> register, bool registered)
    {
        var content = new StackPanel();
        var card = new Border { Child = content, Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 10) };
        card.SetResourceReference(StyleProperty, "Card");
        layout.Children.Add(card);
        content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        var help = new TextBlock { Text = detail, Margin = new Thickness(0, 3, 0, 7) };
        help.SetResourceReference(StyleProperty, "Hint");
        content.Children.Add(help);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var modifier = new ComboBox
        {
            ItemsSource = Modifiers, DisplayMemberPath = nameof(ModifierOption.Label), Width = 140,
            SelectedItem = Modifiers.FirstOrDefault(item => (uint)item.Flags == current.Modifiers) ?? Modifiers[0]
        };
        AutomationProperties.SetName(modifier, T($"{title}修饰键", $"{title} modifier"));
        var key = new ComboBox
        {
            ItemsSource = Keys, DisplayMemberPath = nameof(KeyOption.Label), Width = 72, Margin = new Thickness(8, 0, 8, 0),
            SelectedItem = Keys.FirstOrDefault(item => KeyInterop.VirtualKeyFromKey(item.Key) == current.VirtualKey) ?? Keys[0]
        };
        AutomationProperties.SetName(key, T($"{title}主键", $"{title} key"));
        var status = new TextBlock
        {
            Text = registered ? T($"已设为 {current.Display}", $"Set to {current.Display}")
                : T($"{current.Display} 未生效，请更换组合后应用。", $"{current.Display} is unavailable. Apply another shortcut."),
            Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap
        };
        status.SetResourceReference(StyleProperty, "Hint");
        if (!registered) status.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        var apply = new Button { Content = T("应用", "Apply") };
        AutomationProperties.SetName(apply, T($"应用{title}快捷键", $"Apply {title} shortcut"));
        apply.Click += (_, _) =>
        {
            var picked = HotkeyBinding.FromInput(((KeyOption)key.SelectedItem).Key, ((ModifierOption)modifier.SelectedItem).Flags);
            if (picked is null || !register(mode, picked))
            {
                status.Text = picked is null ? T("请为字母或数字选择修饰键。", "Choose a modifier for letters or numbers.") : T("该组合已被占用，请选择其他组合。", "This shortcut is already in use. Choose another combination.");
                status.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                return;
            }
            status.Text = T($"已设为 {picked.Display}", $"Set to {picked.Display}");
            status.ClearValue(TextBlock.ForegroundProperty);
        };
        row.Children.Add(modifier);
        row.Children.Add(key);
        row.Children.Add(apply);
        content.Children.Add(row);
        content.Children.Add(status);
    }
}
