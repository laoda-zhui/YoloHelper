using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace YoloStudio;

internal sealed class MessageDialog : DialogWindow
{
    private MessageDialog(Window? owner, string title, string message, bool warning, string? confirmLabel, string? dismissLabel = null)
    {
        Title = title;
        Width = 470;
        SizeToContent = SizeToContent.Height;
        if (owner is { IsVisible: true }) Owner = owner;
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
        }

        var layout = new DockPanel { Margin = new Thickness(22) };
        Content = layout;

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0)
        };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);

        var dismiss = new Button
        {
            Content = dismissLabel ?? (confirmLabel is null ? T("确定", "OK") : T("取消", "Cancel")),
            IsDefault = true,
            IsCancel = true,
            MinWidth = 84
        };
        if (confirmLabel is null) dismiss.SetResourceReference(StyleProperty, "PrimaryButton");
        actions.Children.Add(dismiss);
        if (confirmLabel is not null)
        {
            var confirm = new Button { Content = confirmLabel, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            confirm.SetResourceReference(StyleProperty, "PrimaryButton");
            confirm.Click += (_, _) => DialogResult = true;
            actions.Children.Add(confirm);
        }
        Loaded += (_, _) => dismiss.Focus();

        var body = new DockPanel();
        layout.Children.Add(body);
        var glyph = new TextBlock
        {
            Text = warning ? "\uE7BA" : "\uE946",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        glyph.SetResourceReference(ForegroundProperty, warning ? "Warning" : "Accent");
        var icon = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(8), Child = glyph,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 12, 0)
        };
        icon.SetResourceReference(BackgroundProperty, warning ? "WarningSurface" : "AccentSurface");
        DockPanel.SetDock(icon, Dock.Left);
        body.Children.Add(icon);

        var text = new TextBox
        {
            Text = message,
            IsReadOnly = true,
            IsTabStop = false,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2, 1, 2)
        };
        AutomationProperties.SetName(text, T("详细信息", "Details"));
        body.Children.Add(text);
    }

    internal static void ShowNotice(Window? owner, string title, string message, bool warning = false) =>
        new MessageDialog(owner, title, message, warning, null).ShowDialog();

    internal static bool Confirm(Window? owner, string title, string message, string confirmLabel, string? dismissLabel = null) =>
        new MessageDialog(owner, title, message, true, confirmLabel, dismissLabel).ShowDialog() == true;
}
