using System.Windows;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

public partial class App : Application
{
    internal static bool SuppressAutomaticUpdateCheck { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        L10n.Initialize(StudioSettings.Load().Language);
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == UpdateInstaller.ApplyArgument)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await UpdateInstaller.RunHelperAsync(e.Args));
            return;
        }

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
}
