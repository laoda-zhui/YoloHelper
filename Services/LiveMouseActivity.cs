using System.Runtime.InteropServices;

namespace YoloStudio.Services;

internal sealed class LiveMouseActivity : IDisposable
{
    private const int MouseHook = 14;
    private const int QuietMilliseconds = 350;
    private const int MouseHookFlagsOffset = 12;
    private const int Injected = 1;
    private readonly HookCallback callback;
    private IntPtr hook;
    private long lastActivity = Environment.TickCount64;

    public LiveMouseActivity()
    {
        callback = OnMouseInput;
        hook = SetWindowsHookEx(MouseHook, callback, GetModuleHandle(null), 0);
    }

    public bool IsMonitoring => hook != IntPtr.Zero;

    public bool IsBusy => Environment.TickCount64 - lastActivity < QuietMilliseconds ||
        IsDown(0x01) || IsDown(0x02) || IsDown(0x04) || IsDown(0x05) || IsDown(0x06);

    private IntPtr OnMouseInput(int code, IntPtr message, IntPtr data)
    {
        if (code == 0 && (Marshal.ReadInt32(data, MouseHookFlagsOffset) & Injected) == 0)
            lastActivity = Environment.TickCount64;
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    public void Dispose()
    {
        if (hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int kind, HookCallback callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
