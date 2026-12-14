using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace YoloStudio;

internal sealed class TrayIcon : IDisposable
{
    private readonly Icon icon;
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Forms.NotifyIcon notification;

    internal TrayIcon(Action activate, Action exit)
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/YoloHelper;component/Assets/YoloHelper.ico"));
        using var stream = resource?.Stream;
        icon = stream is null ? (Icon)SystemIcons.Application.Clone() : new Icon(stream, Forms.SystemInformation.SmallIconSize);

        menu.Items.Add(T("打开 YoloHelper", "Open YoloHelper"), null, (_, _) => activate());
        menu.Items.Add(T("退出 YoloHelper", "Exit YoloHelper"), null, (_, _) => exit());
        notification = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "YoloHelper",
            ContextMenuStrip = menu,
            Visible = true,
        };
        notification.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) activate();
        };
    }

    internal void TrainingFinished(string project)
    {
        try { notification.ShowBalloonTip(5000, "YoloHelper", T($"训练完成 · {project}", $"Training complete · {project}"), Forms.ToolTipIcon.Info); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        notification.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}
