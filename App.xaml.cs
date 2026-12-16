using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

public partial class App : Application
{
    internal void ApplyTheme(int choice)
    {
        bool dark = choice == 1;
        if (choice == 2)
        {
            try { dark = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { dark = false; }
        }
        if (!dark) return;
        var colors = new Dictionary<string,string>
        {
            ["Ink"]="#EDF1FB", ["Muted"]="#B2BED3", ["Canvas"]="#131925", ["SurfaceBrush"]="#202939",
            ["Rule"]="#384760", ["Accent"]="#849DFF", ["AccentSurface"]="#303F68", ["Danger"]="#FFA099",
            ["Warning"]="#FFCF86", ["WarningSurface"]="#48361F", ["PrimaryInk"]="#10182C", ["HoverBrush"]="#2A364D"
        };
        foreach (var (key, value) in colors)
            Resources[key] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value));
    }

    private DesktopInstance? instance;
    private TrayIcon? trayIcon;
    internal void TrainingFinished(string project) => trayIcon?.TrainingFinished(project);
    internal static bool SuppressAutomaticUpdateCheck { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        var settings = StudioSettings.Load();
        L10n.Initialize(settings.Language);
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == UpdateInstaller.ApplyArgument)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await UpdateInstaller.RunHelperAsync(e.Args));
            return;
        }

        using var user = WindowsIdentity.GetCurrent();
        bool uninstallProjects = e.Args is [UninstallProjects.Argument];
        if (uninstallProjects) ShutdownMode = ShutdownMode.OnExplicitShutdown;
        instance = new DesktopInstance($@"Local\YoloHelper.Desktop-{user.User?.Value}");
        if (!instance.TryAcquire())
        {
            if (uninstallProjects)
            {
                UninstallProjects.ShowAppRunning();
                Shutdown(1);
                return;
            }
            if (e.Args is [UpdateInstaller.RestartArgument, var completedJob, _])
                await UpdateInstaller.CleanCompletedJobAsync(completedJob);
            Shutdown();
            return;
        }

        if (uninstallProjects)
        {
            Shutdown(await UninstallProjects.RunAsync(settings));
            return;
        }

        ApplyTheme(settings.Theme);
        InstalledAppRegistration.SyncCurrentVersion();
        instance.Listen(() => Dispatcher.InvokeAsync(ActivateMainWindow, DispatcherPriority.ApplicationIdle));
        trayIcon = new TrayIcon(ActivateMainWindow, () => MainWindow?.Close());

        if (e.Args is [UpdateInstaller.RestartArgument, var job, var result])
        {
            SuppressAutomaticUpdateCheck = result == "failed";
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (MainWindow?.IsLoaded == true) _ = Task.Run(() => UpdateInstaller.CleanCompletedJobAsync(job));
            }, DispatcherPriority.ApplicationIdle);
        }

        if (MainWindow is null)
            StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
    }

    private void ActivateMainWindow()
    {
        if (MainWindow is not { } main) return;
        if (main.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(main);
        var target = Windows.OfType<Window>().LastOrDefault(window => window.IsVisible && window.Owner is not null) ?? main;
        if (target.Activate() || target.Topmost) return;
        target.Topmost = true;
        target.Activate();
        target.Topmost = false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        trayIcon?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
