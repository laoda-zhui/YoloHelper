using System.Windows;
using System.Windows.Input;

namespace YoloStudio;

internal class DialogWindow : Window
{
    protected internal DialogWindow()
    {
        SetResourceReference(StyleProperty, "DialogWindow");
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => Close()));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        MaxHeight = SystemParameters.WorkArea.Height;
    }
}
