using System.Runtime.InteropServices;
using System.Text;

namespace YoloStudio.Services;

internal sealed partial class LiveWindow
{
    private (IntPtr Handle, uint ProcessId, uint ThreadId) Identity => (handle, processId, threadId);

    internal bool SameWindow(LiveWindow other) => Identity == other.Identity;

    internal static (int X, int Y)? CursorPosition() =>
        GetCursorPos(out NativePoint point) ? (point.X, point.Y) : null;

    internal static LiveWindow? WindowAt(int x, int y) =>
        ReadSelectableWindow(GetAncestor(WindowFromPoint(new NativePoint(x, y)), RootAncestor));

    private static LiveWindow? ReadSelectableWindow(IntPtr window)
    {
        uint thread = GetWindowThreadProcessId(window, out uint process);
        if (thread == 0 || process == Environment.ProcessId || !IsWindowVisible(window) || IsIconic(window) || IsCloaked(window))
            return null;

        var name = new StringBuilder(512);
        if (GetWindowText(window, name, name.Capacity) == 0) return null;
        string title = name.ToString().Trim();
        return title.Length == 0 ? null : new LiveWindow(window, process, thread, title);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);
}
