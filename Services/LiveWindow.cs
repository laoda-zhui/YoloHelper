using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using YoloStudio.Data;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace YoloStudio.Services;

internal enum LiveAction { None, LeftClick, RightClick, KeyPress }

internal sealed partial class LiveWindow(IntPtr handle, uint processId, uint threadId, string title)
{
    private const int MaxFrameDimension = 1280;
    private const uint RootAncestor = 2;
    private const uint NextWindow = 2;
    private const uint InMenuOrMove = 0x001E;
    private const int ExtendedFrameBounds = 9;
    private const int Cloaked = 14;
    private const uint SourceCopy = 0x00CC0020;
    private const uint MouseMoveAbsolute = 0xC001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint KeyExtended = 0x0001;
    private const uint KeyUp = 0x0002;

    private LiveCaptureArea? capturedArea;
    private Rect? capturedRegion;

    public string Title { get; } = title;
    public bool IsAvailable => GetWindowThreadProcessId(handle, out uint owner) == threadId && owner == processId;
    public bool IsForeground => GetForegroundWindow() == handle && IsShown;
    private bool IsShown => IsAvailable &&
        IsWindowVisible(handle) && !IsIconic(handle) && !IsCloaked(handle);

    public override string ToString() => Title;

    public static IReadOnlyList<LiveWindow> List()
    {
        var windows = new List<LiveWindow>();
        EnumWindows((window, _) =>
        {
            if (ReadSelectableWindow(window) is { } target) windows.Add(target);
            return true;
        }, IntPtr.Zero);
        return windows.OrderBy(window => window.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public bool TryCaptureJpeg(Stream output, Rect? region, out LiveCaptureArea area)
    {
        capturedArea = null;
        // An exposed background window can supply a preview, never an input action.
        bool foreground = IsForeground;
        if (!TryCaptureJpegCore(output, region, out area, requireForeground: foreground)) return false;
        if (foreground && IsForeground) capturedArea = area;
        capturedRegion = region;
        return true;
    }

    public BitmapSource? TryCapturePreview(out LiveCaptureArea area, bool visibleOnly = false)
    {
        using var output = new MemoryStream();
        if (!TryCaptureJpegCore(output, null, out area, requireForeground: !visibleOnly)) return null;
        output.Position = 0;
        return ProjectImageFile.Decode(output);
    }

    private bool TryCaptureJpegCore(Stream output, Rect? region, out LiveCaptureArea area, bool requireForeground)
    {
        area = default;
        if (!TryGetCaptureArea(region, out var capture, requireForeground)) return false;

        var source = capture.Source;
        double scale = Math.Min(1d, MaxFrameDimension / (double)Math.Max(source.Width, source.Height));
        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var frame = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(frame))
        {
            if (capture.Tiles.Length > 1) graphics.Clear(Drawing.Color.FromArgb(42, 46, 54));
            IntPtr screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero)
                throw new InvalidOperationException(T("无法读取当前屏幕。", "The current screen is unavailable."));
            try
            {
                IntPtr canvas = graphics.GetHdc();
                try
                {
                    SetStretchBltMode(canvas, 3);
                    int X(int x) => (int)Math.Round((x - source.Left) * (double)width / source.Width);
                    int Y(int y) => (int)Math.Round((y - source.Top) * (double)height / source.Height);
                    foreach (var tile in capture.Tiles)
                    {
                        int left = X(tile.Left), top = Y(tile.Top);
                        int w = X(tile.Right) - left, h = Y(tile.Bottom) - top;
                        if (w == 0 || h == 0) continue;
                        if (!StretchBlt(canvas, left, top, w, h, screen, tile.Left, tile.Top, tile.Width, tile.Height, SourceCopy))
                            throw new InvalidOperationException(T("无法采集窗口图像。", "Could not capture the window image."));
                    }
                }
                finally { graphics.ReleaseHdc(canvas); }
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }
        }

        if (!TryGetCaptureArea(region, out var actual, requireForeground) || !capture.SameView(actual)) return false;
        frame.Save(output, Drawing.Imaging.ImageFormat.Jpeg);
        area = capture;
        return true;
    }

    public static bool SupportsKey(Key key) =>
        key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9 or
            >= Key.F1 and <= Key.F12 or Key.Left or Key.Right or Key.Up or Key.Down or Key.Space or Key.Enter or
            Key.Tab or Key.Back or Key.Delete or Key.Insert or Key.Home or Key.End or Key.PageUp or Key.PageDown or
            Key.Oem1 or Key.OemPlus or Key.OemComma or Key.OemMinus or Key.OemPeriod or Key.Oem2 or Key.Oem3 or
            Key.Oem4 or Key.Oem5 or Key.Oem6 or Key.Oem7 or Key.Oem8 or Key.Oem102 or Key.Multiply or
            Key.Add or Key.Subtract or Key.Decimal or Key.Divide;

    public bool TrySend(LiveAction action, LiveKeyBinding binding, double x, double y)
    {
        if (action == LiveAction.None || capturedArea is not { } captured || HasHeldModifier() ||
            !TryGetCaptureArea(capturedRegion, out var actual) || !captured.SameView(actual))
            return false;
        var current = actual.Client;
        var gui = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref gui) || gui.Active != handle || (gui.Flags & InMenuOrMove) != 0)
            return false;

        if (action == LiveAction.KeyPress)
        {
            if (!binding.IsSupported || GetAncestor(gui.Focus, RootAncestor) != handle) return false;
            var key = binding.Key;
            var virtualKey = (ushort)KeyInterop.VirtualKeyFromKey(key);
            if (IsPressed(virtualKey)) return false;
            uint flags = key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Delete or Key.Insert or Key.Home or Key.End or
                Key.PageUp or Key.PageDown or Key.Divide ? KeyExtended : 0;
            var input = new List<Input>(8);
            if (binding.Modifiers.HasFlag(ModifierKeys.Control)) input.Add(Input.ForKey(0xA2, 0));
            if (binding.Modifiers.HasFlag(ModifierKeys.Shift)) input.Add(Input.ForKey(0xA0, 0));
            if (binding.Modifiers.HasFlag(ModifierKeys.Alt)) input.Add(Input.ForKey(0xA4, 0));
            input.Add(Input.ForKey(virtualKey, flags));
            for (int index = input.Count - 1; index >= 0; index--)
            {
                var release = input[index];
                release.Data.Keyboard.Flags |= KeyUp;
                input.Add(release);
            }
            return Send(input.ToArray());
        }

        if (action is not (LiveAction.LeftClick or LiveAction.RightClick) ||
            !double.IsFinite(x) || !double.IsFinite(y) || x is < 0 or > 1 || y is < 0 or > 1 ||
            gui.Capture != IntPtr.Zero || IsPressed(0x01) || IsPressed(0x02) || IsPressed(0x04))
            return false;

        var point = new NativePoint(current.Left + Math.Min(current.Width - 1, (int)(x * current.Width)),
            current.Top + Math.Min(current.Height - 1, (int)(y * current.Height)));
        var screen = Forms.SystemInformation.VirtualScreen;
        if (!screen.Contains(point.X, point.Y) || GetAncestor(WindowFromPoint(point), RootAncestor) != handle)
            return false;

        bool left = action == LiveAction.LeftClick;
        uint down = left ? MouseLeftDown : MouseRightDown;
        uint up = left ? MouseLeftUp : MouseRightUp;
        if (!GetCursorPos(out NativePoint previous)) return false;
        var mouseInputs = new[]
        {
            Input.ForMouse(AbsoluteCoordinate(point.X - screen.Left, screen.Width), AbsoluteCoordinate(point.Y - screen.Top, screen.Height), MouseMoveAbsolute),
            Input.ForMouse(0, 0, down),
            Input.ForMouse(0, 0, up),
            Input.ForMouse(AbsoluteCoordinate(previous.X - screen.Left, screen.Width), AbsoluteCoordinate(previous.Y - screen.Top, screen.Height), MouseMoveAbsolute)
        };
        int inputSize = Marshal.SizeOf<Input>();
        uint sent = SendInput(3, mouseInputs[..3], inputSize);
        if (sent == 3)
        {
            Thread.Sleep(25);
            if (SendInput(1, [mouseInputs[^1]], inputSize) != 1) SetCursorPos(previous.X, previous.Y);
            return true;
        }

        if (sent is > 0 and < 3)
        {
            var recovery = new List<Input>(2);
            if (sent == 2) recovery.Add(Input.ForMouse(0, 0, up));
            recovery.Add(mouseInputs[^1]);
            if (SendInput((uint)recovery.Count, recovery.ToArray(), inputSize) != recovery.Count)
                SetCursorPos(previous.X, previous.Y);
        }
        return false;
    }

    private bool Send(Input[] input)
    {
        if (!IsForeground) return false;
        int stride = Marshal.SizeOf<Input>();
        uint sent = SendInput((uint)input.Length, input, stride);
        if (sent == input.Length) return true;
        // Release keys held by a partially accepted batch.
        int remaining = Math.Min((int)sent, input.Length - (int)sent);
        if (remaining > 0) SendInput((uint)remaining, input[^remaining..], stride);
        return false;
    }

    private bool TryGetCaptureArea(Rect? region, out LiveCaptureArea area, bool requireForeground = true)
    {
        area = default;
        bool CanCapture() => requireForeground ? IsForeground : IsShown;
        if (!CanCapture() || !TryGetClient(out var client) ||
            !LiveCaptureArea.TryCreate(client, region, out var requested)) return false;

        using var visible = new Drawing.Region();
        visible.MakeEmpty();
        foreach (var screen in Forms.Screen.AllScreens) visible.Union(screen.Bounds);

        var window = GetTopWindow(IntPtr.Zero);
        // Windows above the selected client can enter a desktop capture, including always-on-top overlays.
        for (int count = 0; count < 8192 && window != IntPtr.Zero && window != handle; count++)
        {
            if (IsWindowVisible(window) && !IsIconic(window) && !IsCloaked(window))
            {
                if (DwmGetWindowAttribute(window, ExtendedFrameBounds, out NativeRect position, Marshal.SizeOf<NativeRect>()) != 0 &&
                    !GetWindowRect(window, out position)) return false;
                var obstacle = Drawing.Rectangle.FromLTRB(position.Left, position.Top, position.Right, position.Bottom);
                if (requested.Source.IntersectsWith(obstacle)) visible.Exclude(obstacle);
            }
            window = GetWindow(window, NextWindow);
        }
        return window == handle && CanCapture() && requested.TryClip(visible, out area);
    }

    private bool TryGetClient(out Drawing.Rectangle bounds)
    {
        bounds = default;
        if (!GetClientRect(handle, out var client) || client.Right <= 0 || client.Bottom <= 0) return false;
        var origin = new NativePoint(0, 0);
        if (!ClientToScreen(handle, ref origin)) return false;
        bounds = new Drawing.Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
        return true;
    }

    private static int AbsoluteCoordinate(int pixel, int extent) => (int)((2L * pixel + 1) * 65536 / (2L * extent));
    private static bool IsPressed(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    private static bool HasHeldModifier() => IsPressed(0x10) || IsPressed(0x11) || IsPressed(0x12) || IsPressed(0x5B) || IsPressed(0x5C);
    private static bool IsCloaked(IntPtr window) => DwmGetWindowAttribute(window, Cloaked, out int value, sizeof(int)) == 0 && value != 0;

    [StructLayout(LayoutKind.Sequential)]
    private record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public NativeRect CaretBounds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;

        public static Input ForMouse(int x, int y, uint flags) =>
            new() { Data = new InputData { Mouse = new MouseInput { X = x, Y = y, Flags = flags } } };

        public static Input ForKey(ushort key, uint flags) =>
            new() { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = key, Flags = flags } } };
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public UIntPtr ExtraInfo;
    }

    private delegate bool EnumWindowProc(IntPtr window, IntPtr argument);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr argument);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] Input[] input, int size);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr target, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
