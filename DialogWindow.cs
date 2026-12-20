using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace YoloStudio;

internal class DialogWindow : Window
{
    private bool fitting;

    protected internal DialogWindow()
    {
        SetResourceReference(StyleProperty, "DialogWindow");
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => Close()));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        MaxHeight = SystemParameters.WorkArea.Height;
        Loaded += (_, _) => FitToScreen();
        DpiChanged += (_, _) => FitToScreen();
        SizeChanged += (_, _) =>
        {
            if (SizeToContent != SizeToContent.Manual) FitToScreen();
        };
    }

    // Expanding advanced options can push the bottom action row below the taskbar.
    // Wait for the HWND to take its new size before checking its actual monitor.
    private void FitToScreen()
    {
        if (fitting || !IsLoaded) return;
        fitting = true;
        Dispatcher.InvokeAsync(() =>
        {
            fitting = false;
            if (IsVisible && WindowState == WindowState.Normal) PopupPlacement.FitDialog(this);
        }, DispatcherPriority.Loaded);
    }
}
