using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using YoloStudio.Services;
using Forms = System.Windows.Forms;

namespace YoloStudio;

internal sealed partial class LivePredictionDialog
{
    private readonly TextBlock windowPickerHint = new() { Margin = new Thickness(0, -5, 0, 10) };
    private Window? windowPicker;

    private Button CreateWindowPickerButton()
    {
        var button = new Button
        {
            Width = 40, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0),
            Content = new TextBlock { Text = "\uE962", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16 },
            ToolTip = T("用鼠标选择目标窗口", "Pick a target window with the mouse")
        };
        AutomationProperties.SetName(button, T("用鼠标选择目标窗口", "Pick a target window with the mouse"));
        button.SetResourceReference(ForegroundProperty, "Accent");
        windowPickerHint.SetResourceReference(StyleProperty, "Hint");
        AutomationProperties.SetLiveSetting(windowPickerHint, AutomationLiveSetting.Polite);
        RestorePickerHint();

        button.Click += (_, _) => BeginWindowPick(button);
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            BeginWindowPick(button);
        };
        Closed += (_, _) => EndWindowPick();
        return button;
    }

    private void BeginWindowPick(Button button, bool invalidTarget = false)
    {
        if (windowPicker is not null) return;
        var desktop = Forms.SystemInformation.VirtualScreen;
        Point iconOrigin = button.PointToScreen(default);
        Point iconEnd = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
        var icon = new Rect(iconOrigin, iconEnd);

        // Hit-test the nearly transparent overlay to absorb input before querying the underlying window.
        var picker = new Window
        {
            Owner = this, WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
            AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false,
            Cursor = Cursors.Cross, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
        };
        windowPicker = picker;
        void PositionPicker()
        {
            SetWindowPos(new WindowInteropHelper(picker).Handle, new IntPtr(-1),
                desktop.Left, desktop.Top, desktop.Width, desktop.Height, 0x0010);
        }
        picker.SourceInitialized += (_, _) => PositionPicker();
        picker.Loaded += (_, _) => PositionPicker();
        picker.Deactivated += (_, _) => _ = Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(windowPicker, picker)) EndWindowPick();
        }, DispatcherPriority.Input);
        picker.Closed += (_, _) =>
        {
            if (!ReferenceEquals(windowPicker, picker)) return;
            windowPicker = null;
            RestorePickerHint();
        };
        picker.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            EndWindowPick();
        };
        picker.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            EndWindowPick();
        };
        picker.PreviewMouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (LiveWindow.CursorPosition() is not { } point || icon.Contains(new Point(point.X, point.Y))) return;
            EndWindowPick();

            var target = LiveWindow.WindowAt(point.X, point.Y);
            var available = target is null ? [] : LiveWindow.List();
            var selected = target is null ? null : available.FirstOrDefault(target.SameWindow);
            if (selected is null)
            {
                BeginWindowPick(button, invalidTarget: true);
                return;
            }

            windows.ItemsSource = available;
            windows.SelectedItem = selected;
            windows.Focus();
        };
        error.Text = "";
        windowPickerHint.Text = invalidTarget
            ? T("这里没有可选窗口。请点击可见的目标程序，或按 Esc 退出点选。",
                "No selectable window here. Click a visible target app or press Esc to stop picking.")
            : T("移动到目标窗口后单击，或按住鼠标图标拖过去再松开。按 Esc 取消。",
                "Click the target window, or drag from the mouse icon and release over it. Press Esc to cancel.");
        picker.Show();
    }

    private void EndWindowPick()
    {
        if (windowPicker is not { } picker) return;
        windowPicker = null;
        picker.Close();
        RestorePickerHint();
    }

    private void RestorePickerHint() =>
        windowPickerHint.Text = T("点击鼠标图标后，在屏幕上点选目标窗口。",
            "Select the mouse icon to pick a window on the screen.");

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
