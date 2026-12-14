using System.Drawing;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using Forms = System.Windows.Forms;

namespace YoloStudio;

internal sealed class TrayIcon : Forms.NativeWindow, IDisposable
{
    private const int Callback = 0x8001, BalloonShown = 0x402, BalloonClicked = 0x405;
    private const uint Add = 0, Modify = 1, Delete = 2;
    private const uint MessageFlag = 1, IconFlag = 2, TipFlag = 4, InfoFlag = 16;
    private const uint Information = 1, NoSound = 16, RespectQuietTime = 128;
    private readonly int taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Icon icon;
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Action activate;
    private readonly SoundPlayer? ding;
    private bool pending;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyData
    {
        public int Size;
        public IntPtr Window;
        public uint Id, Flags, CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? Title;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint command, ref NotifyData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    internal TrayIcon(Action activate, Action exit)
    {
        this.activate = activate;
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/YoloHelper;component/Assets/YoloHelper.ico"));
        using var stream = resource?.Stream;
        icon = stream is null ? (Icon)SystemIcons.Application.Clone() : new Icon(stream, Forms.SystemInformation.SmallIconSize);
        menu.Items.Add(T("打开 YoloHelper", "Open YoloHelper"), null, (_, _) => activate());
        menu.Items.Add(T("退出 YoloHelper", "Exit YoloHelper"), null, (_, _) => exit());
        if (typeof(TrayIcon).Assembly.GetManifestResourceStream("YoloHelper.TrainingDing.wav") is { } sound)
            ding = new SoundPlayer(sound);
        CreateHandle(new Forms.CreateParams());
        Register();
    }

    private NotifyData Data() => new() { Size = Marshal.SizeOf<NotifyData>(), Window = Handle, Id = 1 };

    private void Register()
    {
        var data = Data();
        data.Flags = MessageFlag | IconFlag | TipFlag;
        data.CallbackMessage = Callback;
        data.Icon = icon.Handle;
        data.Tip = "YoloHelper";
        Shell_NotifyIcon(Add, ref data);
    }

    internal void TrainingFinished(string project)
    {
        var data = Data();
        data.Flags = InfoFlag;
        data.Title = "YoloHelper";
        data.Info = T($"训练完成 · {project}", $"Training complete · {project}");
        data.InfoFlags = Information | NoSound | RespectQuietTime;
        data.Timeout = 5000;
        pending = true;
        if (!Shell_NotifyIcon(Modify, ref data)) pending = false;
    }

    protected override void WndProc(ref Forms.Message m)
    {
        if (m.Msg == taskbarCreated && taskbarCreated != 0) Register();
        if (m.Msg == Callback && m.WParam == 1)
        {
            switch ((int)m.LParam)
            {
                case 0x202: // WM_LBUTTONUP
                case BalloonClicked:
                    activate();
                    break;
                case 0x205: // WM_RBUTTONUP
                    SetForegroundWindow(Handle);
                    menu.Show(Forms.Cursor.Position);
                    break;
                case BalloonShown when pending:
                    pending = false;
                    try { ding?.Play(); }
                    catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException)
                    { System.Diagnostics.Trace.TraceWarning("Training chime: {0}", e.Message); }
                    break;
            }
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        var data = Data();
        Shell_NotifyIcon(Delete, ref data);
        DestroyHandle();
        ding?.Stream?.Dispose();
        ding?.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}
