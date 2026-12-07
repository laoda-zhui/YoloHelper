using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class ScreenshotModesDialog : Window
{
    private sealed record ModifierOption(ModifierKeys Flags, string Label);
    private sealed record KeyOption(Key Key, string Label);

    private static readonly ModifierOption[] Modifiers =
    [
        new(ModifierKeys.None, "无修饰键"),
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

    public ScreenshotModesDialog(HotkeyBinding region, HotkeyBinding fullScreen, Func<ScreenshotMode, HotkeyBinding, bool> register)
    {
        Title = "截图快捷键";
        Width = 490;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var content = new StackPanel { Margin = new Thickness(20) };
        Content = content;
        AddMode(content, ScreenshotMode.FullScreen, "快速全屏截图", "立即截取鼠标所在的屏幕。", fullScreen, register);
        AddMode(content, ScreenshotMode.Region, "指定区域截图", "在鼠标所在的屏幕上拖选截图区域。", region, register);
        var hint = new TextBlock { Text = "字母和数字需搭配修饰键。F1–F11 可单独使用。", Margin = new Thickness(0, 0, 0, 12) };
        hint.SetResourceReference(StyleProperty, "Hint");
        content.Children.Add(hint);
        var close = new Button { Content = "关闭", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        content.Children.Add(close);
    }

    private static void AddMode(Panel content, ScreenshotMode mode, string title, string detail, HotkeyBinding current,
        Func<ScreenshotMode, HotkeyBinding, bool> register)
    {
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
        AutomationProperties.SetName(modifier, $"{title}修饰键");
        var key = new ComboBox
        {
            ItemsSource = Keys, DisplayMemberPath = nameof(KeyOption.Label), Width = 72, Margin = new Thickness(8, 0, 8, 0),
            SelectedItem = Keys.FirstOrDefault(item => KeyInterop.VirtualKeyFromKey(item.Key) == current.VirtualKey) ?? Keys[0]
        };
        AutomationProperties.SetName(key, $"{title}主键");
        var status = new TextBlock
        {
            Text = $"已设为 {current.Display}", Margin = new Thickness(0, 5, 0, 16), TextWrapping = TextWrapping.Wrap
        };
        status.SetResourceReference(StyleProperty, "Hint");
        var apply = new Button { Content = "应用" };
        AutomationProperties.SetName(apply, $"应用{title}快捷键");
        apply.Click += (_, _) =>
        {
            var picked = HotkeyBinding.FromInput(((KeyOption)key.SelectedItem).Key, ((ModifierOption)modifier.SelectedItem).Flags);
            if (picked is null || !register(mode, picked))
            {
                status.Text = picked is null ? "请为字母或数字选择修饰键。" : "该组合已被占用，请选择其他组合。";
                status.Foreground = Brushes.Firebrick;
                return;
            }
            status.Text = $"已设为 {picked.Display}";
            status.ClearValue(TextBlock.ForegroundProperty);
        };
        row.Children.Add(modifier);
        row.Children.Add(key);
        row.Children.Add(apply);
        content.Children.Add(row);
        content.Children.Add(status);
    }
}
