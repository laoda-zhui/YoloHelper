using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Screen = System.Windows.Forms.Screen;

namespace YoloStudio;

// WPF can report an open popup while the native popup window is still at the
// desktop origin. Check the actual window once layout and any DPI change settle.
internal static class PopupPlacement
{
    private const uint KeepSizeOrderAndFocus = 0x0001 | 0x0004 | 0x0010 | 0x0200;

    internal static void FitDialog(Window dialog)
    {
        if (PresentationSource.FromVisual(dialog) is not HwndSource source ||
            !GetWindowRect(source.Handle, out var frame)) return;
        var work = Screen.FromHandle(source.Handle).WorkingArea;
        if (work.Width <= 0 || work.Height <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(dialog);
        dialog.MaxWidth = work.Width / dpi.DpiScaleX;
        dialog.MaxHeight = work.Height / dpi.DpiScaleY;
        int x = Math.Clamp(frame.Left, work.Left, Math.Max(work.Left, work.Right - (frame.Right - frame.Left)));
        int y = Math.Clamp(frame.Top, work.Top, Math.Max(work.Top, work.Bottom - (frame.Bottom - frame.Top)));
        if (x != frame.Left || y != frame.Top)
            SetWindowPos(source.Handle, 0, x, y, 0, 0, KeepSizeOrderAndFocus);
    }

    internal static void MenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { PlacementTarget: FrameworkElement target } menu) return;
        DismissWhenDetached(menu, target, () => menu.IsOpen = false);
        if (menu.Placement is PlacementMode.Bottom or PlacementMode.Right)
            Check(menu, target, menu.Placement, menu.HorizontalOffset, menu.VerticalOffset);
        else if (target is ListBox && menu.Placement is PlacementMode.MousePoint or PlacementMode.Mouse)
            Check(menu, target, PlacementMode.MousePoint, 0, 0);
    }

    internal static void DropDownOpened(Popup popup)
    {
        if (popup.PlacementTarget is ComboBox target && popup.Child is FrameworkElement content)
        {
            DismissWhenDetached(content, target, () => target.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false));
            Check(content, target, PlacementMode.Bottom, 0, 0);
        }
    }

    // Native popup windows do not follow an owner dragged across monitors.
    // A hidden or moved trigger must not leave a clickable menu behind.
    private static void DismissWhenDetached(FrameworkElement surface, FrameworkElement target, Action dismiss)
    {
        if (Window.GetWindow(target) is not { } owner) return;
        owner.LocationChanged += Moved;
        owner.StateChanged += Moved;
        owner.SizeChanged += Moved;
        owner.DpiChanged += Moved;
        target.IsVisibleChanged += VisibilityChanged;
        surface.Unloaded += Unloaded;

        void Moved(object? sender, EventArgs args) => dismiss();
        void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            if (!target.IsVisible) dismiss();
        }
        void Unloaded(object sender, RoutedEventArgs args)
        {
            owner.LocationChanged -= Moved;
            owner.StateChanged -= Moved;
            owner.SizeChanged -= Moved;
            owner.DpiChanged -= Moved;
            target.IsVisibleChanged -= VisibilityChanged;
            surface.Unloaded -= Unloaded;
        }
    }

    private static void Check(FrameworkElement surface, FrameworkElement target, PlacementMode mode,
        double offsetX, double offsetY)
    {
        var pointer = mode == PlacementMode.MousePoint ? System.Windows.Forms.Cursor.Position : default;
        void Align()
        {
            if (!target.IsVisible || !surface.IsVisible ||
                PresentationSource.FromVisual(target) is not HwndSource owner ||
                PresentationSource.FromVisual(surface) is not HwndSource popup ||
                owner.Handle == popup.Handle || popup.Handle == 0 ||
                !GetWindowRect(popup.Handle, out var frame)) return;

            // PointToScreen and GetWindowRect both use physical screen pixels in
            // this per-monitor DPI aware process. Scale only the XAML offsets.
            Drawing.Rectangle anchor;
            if (mode == PlacementMode.MousePoint)
                anchor = new Drawing.Rectangle(pointer, new Drawing.Size(1, 1));
            else
            {
                var start = target.PointToScreen(new Point());
                var end = target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight));
                anchor = Drawing.Rectangle.FromLTRB((int)Math.Round(start.X), (int)Math.Round(start.Y),
                    (int)Math.Round(end.X), (int)Math.Round(end.Y));
            }
            var work = Screen.FromRectangle(anchor).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(target);
            var size = new Drawing.Size(frame.Right - frame.Left, frame.Bottom - frame.Top);
            if (size.Width <= 0 || size.Height <= 0) return;
            var point = Position(anchor, size, work, mode, (int)Math.Round(offsetX * dpi.DpiScaleX),
                (int)Math.Round(offsetY * dpi.DpiScaleY));
            if (Math.Abs(frame.Left - point.X) <= 2 && Math.Abs(frame.Top - point.Y) <= 2) return;
            SetWindowPos(popup.Handle, 0, point.X, point.Y, 0, 0, KeepSizeOrderAndFocus);
        }

        // Check before normal input, then once more after any queued WPF reposition.
        surface.Dispatcher.InvokeAsync(Align, DispatcherPriority.Loaded);
        surface.Dispatcher.InvokeAsync(Align, DispatcherPriority.ContextIdle);
    }

    internal static Drawing.Point Position(Drawing.Rectangle anchor, Drawing.Size size, Drawing.Rectangle work,
        PlacementMode mode, int dx, int dy)
    {
        var visible = Drawing.Rectangle.Intersect(anchor, work);
        if (visible.Width > 0 && visible.Height > 0) anchor = visible;
        int x = anchor.Left + dx, y = anchor.Bottom + dy;
        if (mode == PlacementMode.Right)
        {
            x = anchor.Right + dx;
            y = anchor.Top + dy;
            if (x + size.Width > work.Right && anchor.Left - work.Left > work.Right - anchor.Right)
                x = anchor.Left - size.Width - dx;
        }
        else
        {
            if (y + size.Height > work.Bottom && anchor.Top - work.Top > work.Bottom - anchor.Bottom)
                y = anchor.Top - size.Height - dy;
            if (x + size.Width > work.Right && anchor.Right - size.Width >= work.Left)
                x = anchor.Right - size.Width - dx;
        }
        return new Drawing.Point(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - size.Width)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - size.Height)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Bounds bounds);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
