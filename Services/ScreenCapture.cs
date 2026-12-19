using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Drawing = System.Drawing;

namespace YoloStudio.Services;

internal enum ScreenshotMode { Region, FullScreen }

internal sealed record HotkeyBinding(uint Modifiers, uint VirtualKey, string Display)
{
    public static HotkeyBinding Default { get; } = new(3, 0x53, "Ctrl+Alt+S");
    public static HotkeyBinding FullScreenDefault { get; } = new(3, 0x46, "Ctrl+Alt+F");

    public static HotkeyBinding? FromInput(Key key, ModifierKeys modifiers)
    {
        if (modifiers.HasFlag(ModifierKeys.Windows)) return null;
        var validKey = key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F11;
        if (!validKey || (modifiers == ModifierKeys.None && key is not (>= Key.F1 and <= Key.F11))) return null;

        var parts = new List<string>();
        uint flags = 0;
        if (modifiers.HasFlag(ModifierKeys.Control)) { flags |= 2; parts.Add("Ctrl"); }
        if (modifiers.HasFlag(ModifierKeys.Alt)) { flags |= 1; parts.Add("Alt"); }
        if (modifiers.HasFlag(ModifierKeys.Shift)) { flags |= 4; parts.Add("Shift"); }
        var keyName = key.ToString();
        parts.Add(key is >= Key.D0 and <= Key.D9 ? keyName[1..] : keyName);
        return new HotkeyBinding(flags, (uint)KeyInterop.VirtualKeyFromKey(key), string.Join('+', parts));
    }
}

internal sealed class ScreenshotHotkey : IDisposable
{
    private const int MessageId = 0x0312;
    private const int FirstId = 0x4321;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource window;
    private readonly Action<ScreenshotMode> onPressed;
    private readonly Dictionary<ScreenshotMode, (int Id, HotkeyBinding Key)> active = new();
    private const int LiveStopId = 0x43F0;
    private Action? stopLive;

    public ScreenshotHotkey(Window owner, Action<ScreenshotMode> onPressed)
    {
        window = HwndSource.FromHwnd(new WindowInteropHelper(owner).Handle)
            ?? throw new InvalidOperationException(T(
                "截图快捷键需要已初始化的应用窗口。",
                "Initialize the application window before registering a screenshot shortcut."));
        this.onPressed = onPressed;
        window.AddHook(WindowMessage);
    }

    public bool TryRegister(ScreenshotMode mode, HotkeyBinding next)
    {
        if (active.TryGetValue(mode, out var previous) && SameKey(previous.Key, next)) return true;
        if (active.Values.Any(item => SameKey(item.Key, next))) return false;

        var first = FirstId + (int)mode * 2;
        var id = previous.Id == first ? first + 1 : first;
        if (!RegisterHotKey(window.Handle, id, next.Modifiers | NoRepeat, next.VirtualKey)) return false;
        if (previous.Id != 0) UnregisterHotKey(window.Handle, previous.Id);
        active[mode] = (id, next);
        return true;
    }

    // ShowDialog disables the owner HWND without necessarily changing WPF IsEnabled.
    internal static bool CanReceiveCapture(Window window) =>
        window.IsEnabled && IsWindowEnabled(new WindowInteropHelper(window).Handle);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    private static bool SameKey(HotkeyBinding left, HotkeyBinding right) =>
        left.Modifiers == right.Modifiers && left.VirtualKey == right.VirtualKey;

    public bool TryRegisterLiveStop(Action stop)
    {
        if (stopLive is not null || !RegisterHotKey(window.Handle, LiveStopId, 3 | NoRepeat, 0x7B)) return false;
        stopLive = stop;
        return true;
    }

    public void UnregisterLiveStop()
    {
        if (stopLive is null) return;
        UnregisterHotKey(window.Handle, LiveStopId);
        stopLive = null;
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != MessageId) return IntPtr.Zero;
        if (wParam.ToInt32() == LiveStopId)
        {
            handled = true;
            stopLive?.Invoke();
            return IntPtr.Zero;
        }
        foreach (var (mode, registered) in active)
        {
            if (wParam.ToInt32() != registered.Id) continue;
            handled = true;
            _ = window.Dispatcher.InvokeAsync(() => onPressed(mode));
            break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterLiveStop();
        foreach (var binding in active.Values) UnregisterHotKey(window.Handle, binding.Id);
        active.Clear();
        window.RemoveHook(WindowMessage);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}

internal sealed class RegionCapture : Window
{
    private readonly BitmapSource snapshot;
    private readonly Drawing.Rectangle bounds;
    private readonly Grid surface = new() { ClipToBounds = true, Cursor = Cursors.Cross };
    private readonly Canvas overlay = new() { IsHitTestVisible = false };
    private readonly Rectangle selection = new()
    {
        StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(35, 65, 91, 213)),
        Visibility = Visibility.Collapsed
    };
    private Point? origin;
    private CroppedBitmap? result;

    private RegionCapture(BitmapSource snapshot, Drawing.Rectangle bounds)
    {
        this.snapshot = snapshot;
        this.bounds = bounds;
        Title = T("框选截图区域 · Esc 取消", "Select a screenshot area · Esc to cancel");
        ShowInTaskbar = false;
        Topmost = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        Content = surface;
        surface.Children.Add(new Image { Source = snapshot, Stretch = Stretch.Fill });
        surface.Children.Add(overlay);
        overlay.Children.Add(selection);
        selection.SetResourceReference(Shape.StrokeProperty, "Accent");
        var tip = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(13, 8, 13, 8),
            IsHitTestVisible = false,
            Child = new TextBlock { Text = T(
                "拖选截图区域，松开鼠标加入项目 · Esc 取消",
                "Drag to select an area, then release to add it to the project · Esc to cancel") }
        };
        tip.SetResourceReference(StyleProperty, "Card");
        surface.Children.Add(tip);
        SourceInitialized += (_, _) => PositionWindow();
        Loaded += (_, _) => { PositionWindow(); Activate(); Focus(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        surface.MouseRightButtonUp += (_, _) => Close();
        surface.MouseLeftButtonDown += (_, e) =>
        {
            origin = e.GetPosition(surface);
            surface.CaptureMouse();
            DrawSelection(origin.Value);
        };
        surface.MouseMove += (_, e) => { if (origin is not null) DrawSelection(e.GetPosition(surface)); };
        surface.MouseLeftButtonUp += (_, e) => Finish(e.GetPosition(surface));
    }

    public static BitmapSource? Select()
    {
        var (snapshot, bounds) = CaptureMonitor();
        var picker = new RegionCapture(snapshot, bounds);
        picker.ShowDialog();
        return picker.result;
    }

    public static BitmapSource CaptureFullScreen() => CaptureMonitor().Image;

    private static (BitmapSource Image, Drawing.Rectangle Bounds) CaptureMonitor()
    {
        if (!GetCursorPos(out var cursor)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var bounds = System.Windows.Forms.Screen.FromPoint(new Drawing.Point(cursor.X, cursor.Y)).Bounds;
        using var bitmap = new Drawing.Bitmap(bounds.Width, bounds.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Location, Drawing.Point.Empty, bounds.Size);
        var nativeBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(nativeBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var snapshot = new WriteableBitmap(source);
            snapshot.Freeze();
            return (snapshot, bounds);
        }
        finally { DeleteObject(nativeBitmap); }
    }

    private void PositionWindow()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (!SetWindowPos(handle, new IntPtr(-1), bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private Rect SelectedArea(Point endpoint)
    {
        var clamped = new Point(Math.Clamp(endpoint.X, 0, surface.ActualWidth), Math.Clamp(endpoint.Y, 0, surface.ActualHeight));
        return new Rect(origin!.Value, clamped);
    }

    private void DrawSelection(Point endpoint)
    {
        var area = SelectedArea(endpoint);
        Canvas.SetLeft(selection, area.X);
        Canvas.SetTop(selection, area.Y);
        selection.Width = area.Width;
        selection.Height = area.Height;
        selection.Visibility = Visibility.Visible;
    }

    private void Finish(Point endpoint)
    {
        if (origin is null) return;
        var area = SelectedArea(endpoint);
        origin = null;
        surface.ReleaseMouseCapture();
        var scaleX = snapshot.PixelWidth / surface.ActualWidth;
        var scaleY = snapshot.PixelHeight / surface.ActualHeight;
        var x = (int)Math.Floor(area.Left * scaleX);
        var y = (int)Math.Floor(area.Top * scaleY);
        var right = Math.Min(snapshot.PixelWidth, (int)Math.Ceiling(area.Right * scaleX));
        var bottom = Math.Min(snapshot.PixelHeight, (int)Math.Ceiling(area.Bottom * scaleY));
        if (right - x < 2 || bottom - y < 2) { selection.Visibility = Visibility.Collapsed; return; }
        result = new CroppedBitmap(snapshot, new Int32Rect(x, y, right - x, bottom - y));
        result.Freeze();
        Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr objectHandle);
}
