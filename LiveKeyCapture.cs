using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

internal readonly record struct LiveKeyBinding(Key Key, ModifierKeys Modifiers)
{
    private const ModifierKeys ControlAlt = ModifierKeys.Control | ModifierKeys.Alt;
    private const ModifierKeys SupportedModifiers = ControlAlt | ModifierKeys.Shift;

    public bool IsSupported => LiveWindow.SupportsKey(Key) && (Modifiers & ~SupportedModifiers) == 0 &&
        !IsReserved;

    public bool IsReserved => Modifiers.HasFlag(ModifierKeys.Windows) ||
        Modifiers.HasFlag(ModifierKeys.Alt) && Key is Key.F4 or Key.Tab or Key.Space or Key.Escape ||
        Modifiers == ControlAlt && Key == Key.F12 ||
        Modifiers.HasFlag(ControlAlt) && Key == Key.Delete ||
        Modifiers.HasFlag(ModifierKeys.Control) && Key == Key.Escape;

    public string Display
    {
        get
        {
            var names = new List<string>();
            if (Modifiers.HasFlag(ModifierKeys.Control)) names.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Alt)) names.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Shift)) names.Add("Shift");
            if (Modifiers.HasFlag(ModifierKeys.Windows)) names.Add("Win");
            names.Add(Key switch
            {
                >= Key.D0 and <= Key.D9 => ((int)Key - (int)Key.D0).ToString(),
                >= Key.NumPad0 and <= Key.NumPad9 => "Num " + ((int)Key - (int)Key.NumPad0).ToString(),
                Key.Back => "Backspace",
                Key.Prior => "Page Up",
                Key.Next => "Page Down",
                Key.OemSemicolon => ";",
                Key.OemPlus => "+",
                Key.OemComma => ",",
                Key.OemMinus => "-",
                Key.OemPeriod => ".",
                Key.OemQuestion => "/",
                Key.OemTilde => "`",
                Key.OemOpenBrackets => "[",
                Key.OemPipe => "\\",
                Key.OemCloseBrackets => "]",
                Key.OemQuotes => "'",
                _ => Key.ToString()
            });
            return string.Join('+', names);
        }
    }

    public bool Matches(HotkeyBinding binding) =>
        (uint)Modifiers == binding.Modifiers && (uint)KeyInterop.VirtualKeyFromKey(Key) == binding.VirtualKey;
}

internal sealed class LiveKeyCapture : StackPanel
{
    private const int KeyboardHook = 13;
    private const int HotkeyProbeId = 0x43F1;
    private const uint NoRepeat = 0x4000;
    private const int HotkeyAlreadyRegistered = 1409;

    private readonly HotkeyBinding region;
    private readonly HotkeyBinding fullScreen;
    private readonly Button record = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
    private readonly HookCallback handleKey;
    private readonly HashSet<int> pressed = [];
    private IntPtr hook;
    private Window? owner;
    private LiveKeyBinding? selected;
    private LiveKeyBinding? pending;
    private bool completeQueued;

    public LiveKeyCapture(HotkeyBinding region, HotkeyBinding fullScreen)
    {
        this.region = region;
        this.fullScreen = fullScreen;
        handleKey = OnKeyboardEvent;
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
        hint.SetResourceReference(StyleProperty, "Hint");
        Children.Add(record);
        Children.Add(hint);
        ShowBinding();
        record.Click += (_, _) => Begin();
        record.LostKeyboardFocus += (_, _) => Stop();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Stop(); };
        Unloaded += (_, _) => Stop();
    }

    public bool TryGetBinding(out LiveKeyBinding binding, out string error)
    {
        binding = selected ?? default;
        error = hook != IntPtr.Zero
            ? T("请先完成组合键录入，或按 Esc 取消。", "Finish recording the keys or press Esc to cancel.")
            : selected is { } current ? Conflict(current) ?? ""
            : T("请点击录入按键，再按下要执行的键或组合键。", "Select Record keys, then press the key or combination to send.");
        return error.Length == 0;
    }

    private void Begin()
    {
        if (hook != IntPtr.Zero || Window.GetWindow(this) is not { IsActive: true } window || !record.Focus()) return;
        hook = SetWindowsHookEx(KeyboardHook, handleKey, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero)
        {
            SetHint(T("无法开始录入按键，请重新点击录入。", "Could not start recording. Select Record keys and try again."), warning: true);
            return;
        }
        owner = window;
        owner.Deactivated += OnOwnerDeactivated;
        record.Content = T("等待按键…", "Waiting for keys…");
        SetHint(T("按下单键或组合键，松开后保存。Esc 取消。", "Press a key or combination and release to save. Esc cancels."));
    }

    private void OnOwnerDeactivated(object? sender, EventArgs e) => Stop();

    private IntPtr OnKeyboardEvent(int code, IntPtr message, IntPtr data)
    {
        if (code < 0 || owner?.IsActive != true || !record.IsKeyboardFocused)
            return CallNextHookEx(IntPtr.Zero, code, message, data);

        int key = Marshal.ReadInt32(data);
        bool down = message.ToInt32() is 0x0100 or 0x0104;
        if (down)
        {
            if (completeQueued) return CallNextHookEx(IntPtr.Zero, code, message, data);
            if (pressed.Add(key) && ModifierFor(key) == ModifierKeys.None && pending is null)
            {
                ModifierKeys modifiers = pressed.Aggregate(ModifierKeys.None, (pressedModifiers, value) => pressedModifiers | ModifierFor(value));
                if (IsDown(0x10)) modifiers |= ModifierKeys.Shift;
                if (IsDown(0x11)) modifiers |= ModifierKeys.Control;
                if (IsDown(0x12)) modifiers |= ModifierKeys.Alt;
                if (IsDown(0x5B) || IsDown(0x5C)) modifiers |= ModifierKeys.Windows;
                pending = new LiveKeyBinding(KeyInterop.KeyFromVirtualKey(key), modifiers);
            }
            return new IntPtr(1);
        }
        if (!pressed.Remove(key)) return CallNextHookEx(IntPtr.Zero, code, message, data);
        if (pressed.Count == 0 && pending is not null)
        {
            completeQueued = true;
            _ = Dispatcher.InvokeAsync(Complete, DispatcherPriority.Input);
        }
        return new IntPtr(1);
    }

    private void Complete()
    {
        if (hook == IntPtr.Zero || pending is not { } binding) return;
        Stop();
        if (binding is { Key: Key.Escape, Modifiers: ModifierKeys.None }) return;

        string? error = Conflict(binding);
        selected = error is null ? binding : null;
        ShowBinding();
        if (error is not null) SetHint(error, warning: true);
    }

    private void Stop()
    {
        if (hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
        if (owner is not null) owner.Deactivated -= OnOwnerDeactivated;
        owner = null;
        pressed.Clear();
        pending = null;
        completeQueued = false;
        ShowBinding();
    }

    private string? Conflict(LiveKeyBinding binding)
    {
        string name = binding.Display;
        if (binding.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && binding.Key == Key.F12)
            return T($"{name} 用于停止实时识别。请选择其他组合。", $"{name} stops live prediction. Choose different keys.");
        if (binding.Matches(region) || binding.Matches(fullScreen))
            return T($"{name} 已设为截图快捷键。请选择其他组合。", $"{name} is assigned to a screenshot shortcut. Choose different keys.");
        if (binding.IsReserved)
            return T($"{name} 是系统保留组合键。请选择其他组合。", $"{name} is reserved by Windows. Choose different keys.");
        if (!binding.IsSupported)
            return T("该按键无法用于实时识别。请使用字母、数字、功能键等，或搭配 Ctrl、Alt、Shift。",
                "This key cannot be sent. Try a letter, number, function key, or a combination with Ctrl, Alt, or Shift.");
        if (IsRegistered(binding))
            return T($"{name} 已被其他程序占用。请选择其他组合。", $"{name} is already in use by another program. Choose different keys.");
        return null;
    }

    private void ShowBinding()
    {
        record.Content = selected is { } binding ? T($"{binding.Display} · 点击重新录入", $"{binding.Display} · Record again")
            : T("录入按键", "Record keys");
        SetHint(T("可录入单键，或与 Ctrl、Alt、Shift 组合。", "Use a single key or combine it with Ctrl, Alt, or Shift."));
    }

    private void SetHint(string text, bool warning = false)
    {
        hint.Text = text;
        hint.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Danger" : "Muted");
        UIElementAutomationPeer.FromElement(hint)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static ModifierKeys ModifierFor(int key) => key switch
    {
        0x10 or 0xA0 or 0xA1 => ModifierKeys.Shift,
        0x11 or 0xA2 or 0xA3 => ModifierKeys.Control,
        0x12 or 0xA4 or 0xA5 => ModifierKeys.Alt,
        0x5B or 0x5C => ModifierKeys.Windows,
        _ => ModifierKeys.None
    };

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static bool IsRegistered(LiveKeyBinding binding)
    {
        // Windows reserves F12 for the debugger, so RegisterHotKey cannot check that key.
        if (binding.Key == Key.F12) return false;
        if (!RegisterHotKey(IntPtr.Zero, HotkeyProbeId, (uint)binding.Modifiers | NoRepeat,
            (uint)KeyInterop.VirtualKeyFromKey(binding.Key)))
            return Marshal.GetLastWin32Error() == HotkeyAlreadyRegistered;
        UnregisterHotKey(IntPtr.Zero, HotkeyProbeId);
        return false;
    }

    private delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int kind, HookCallback callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
