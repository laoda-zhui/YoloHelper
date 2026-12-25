using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

public partial class App : Application
{
    static App() => EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu),
        System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler(PopupPlacement.MenuOpened));

    private void DropDown_Opened(object sender, EventArgs e) =>
        PopupPlacement.DropDownOpened((System.Windows.Controls.Primitives.Popup)sender);

    private bool? activeDark;
    private int themeChoice;
    private readonly Dictionary<string, object> lightBrushes = new();
    private readonly Dictionary<string, object> darkBrushes = new();

    private void PreferencesChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.InvokeAsync(() => { if (themeChoice == 2) ApplyTheme(2); });
    }

    internal void ApplyTheme(int choice)
    {
        themeChoice = choice;
        bool dark = choice == 1;
        if (choice == 2)
        {
            try { dark = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { dark = false; }
        }
        if (activeDark == dark) return;
        activeDark = dark;
        if (lightBrushes.Count == 0) InitializePalette();
        foreach (var (key, brush) in dark ? darkBrushes : lightBrushes)
            Resources[key] = brush;
    }

    private void InitializePalette()
    {
        Resources["HeadingWeight"] = FontWeights.Medium;
        Resources["HeadingLine"] = 28d;
        Resources["BodyLine"] = 21d;
        Resources["ControlSize"] = 13d;
        Resources["CardRadius"] = new CornerRadius(13);
        Resources["ButtonRadius"] = new CornerRadius(8);

        var colors = new Dictionary<string,string>
        {
            ["Ink"]="#CDD6F4", ["Muted"]="#A6ADC8", ["Canvas"]="#1E1E2E",
            ["SurfaceBrush"]="#262738", ["Rule"]="#393B50", ["Accent"]="#B4BEFE",
            ["AccentSurface"]="#393C55", ["Danger"]="#F38BA8", ["Warning"]="#F9E2AF",
            ["WarningSurface"]="#433942", ["PrimaryInk"]="#1E1E2E", ["HoverBrush"]="#303244",
            ["Sidebar"]="#1F1F2A", ["Field"]="#333545", ["LogSurface"]="#1E1E2E",
            ["Logo"]="#333545", ["LogoInk"]="#CDD6F4", ["DangerSurface"]="#472F40",
            ["DangerRule"]="#634254", ["StarSurface"]="#443A35", ["StarInk"]="#F9E2AF",
            ["PrimaryHover"]="#CDD6F4", ["SuccessSurface"]="#263B39", ["SuccessRule"]="#3B5851",
            ["SuccessInk"]="#A6E3A1", ["SuccessIcon"]="#A6E3A1", ["MoveSurface"]="#393C55"
        };
        foreach (var (key, value) in colors)
        {
            lightBrushes[key] = Resources[key];
            var brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value));
            brush.Freeze();
            darkBrushes[key] = brush;
        }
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
        bool uninstallProjects = e.Args is [UninstallProjects.Argument or UninstallProjects.OptionsArgument];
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
            ApplyTheme(settings.Theme);
            Shutdown(e.Args[0] == UninstallProjects.OptionsArgument
                ? UninstallProjects.Choose(settings)
                : await UninstallProjects.RunAsync(settings));
            return;
        }

        ApplyTheme(settings.Theme);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += PreferencesChanged;
        InstalledAppRegistration.SyncCurrentVersion();
        instance.Listen(() => Dispatcher.InvokeAsync(ActivateMainWindow, DispatcherPriority.ApplicationIdle));
        trayIcon = new TrayIcon(ActivateMainWindow, () => MainWindow?.Close());

        if (e.Args is [UpdateInstaller.RestartArgument, var job, var result])
        {
            SuppressAutomaticUpdateCheck = result == "failed";
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (MainWindow is not YoloStudio.MainWindow { IsLoaded: true } window) return;
                var id = await Task.Run(() => UpdateInstaller.CompletedUpdateId(job, result, Environment.ProcessPath));
                _ = Task.Run(() => UpdateInstaller.CleanCompletedJobAsync(job));
                if (id != null && window.IsLoaded) await window.UpdateCompletedAsync(id);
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
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= PreferencesChanged;
        base.OnExit(e);
    }
}
