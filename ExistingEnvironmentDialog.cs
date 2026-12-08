using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class ExistingEnvironmentDialog : Window
{
    public string? PythonExecutable { get; private set; }

    public ExistingEnvironmentDialog(IReadOnlyList<ExistingEnvironmentCandidate> candidates)
    {
        Title = T("查找已有环境", "Find existing environment");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 700;
        Height = 415;
        MinWidth = 480;
        MinHeight = 340;
        SetResourceReference(BackgroundProperty, "Canvas");

        var layout = new DockPanel { Margin = new Thickness(20) };
        Content = layout;
        var caption = new TextBlock
        {
            Text = candidates.Count == 0 ? T("清单中没有找到装有 YOLO 依赖的环境。可手动选择该环境里的 python.exe。", "No environment with YOLO dependencies was found. You can choose its python.exe manually.") :
                T("从 Conda 清单和已知环境目录找到以下安装。选中后验证 Python、依赖与计算设备。", "Select an environment from the Conda registry or known folders to check Python, dependencies, and compute devices."),
            Margin = new Thickness(0, 0, 0, 12),
        };
        caption.SetResourceReference(StyleProperty, "Hint");
        DockPanel.SetDock(caption, Dock.Top);
        layout.Children.Add(caption);

        var entries = new ListBox { ItemsSource = candidates, DisplayMemberPath = nameof(ExistingEnvironmentCandidate.DisplayName) };
        AutomationProperties.SetName(entries, T("已有的 YOLO 环境", "Existing YOLO environments"));
        ScrollViewer.SetHorizontalScrollBarVisibility(entries, ScrollBarVisibility.Auto);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);

        var browse = new Button { Content = T("手动选择 python.exe", "Browse for python.exe"), Margin = new Thickness(0, 0, 8, 0) };
        browse.Click += (_, _) => DialogResult = true;
        var use = new Button { Content = T("检测并使用", "Check and use"), IsDefault = true, IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
        use.SetResourceReference(StyleProperty, "PrimaryButton");
        use.Click += (_, _) =>
        {
            if (entries.SelectedItem is not ExistingEnvironmentCandidate selected) return;
            PythonExecutable = selected.PythonExecutable;
            DialogResult = true;
        };
        entries.SelectionChanged += (_, _) => use.IsEnabled = entries.SelectedItem is ExistingEnvironmentCandidate;
        entries.MouseDoubleClick += (_, args) =>
        {
            if (args.OriginalSource is not System.Windows.DependencyObject origin ||
                ItemsControl.ContainerFromElement(entries, origin) is not ListBoxItem item || item.Content is not ExistingEnvironmentCandidate selected) return;
            PythonExecutable = selected.PythonExecutable;
            DialogResult = true;
        };
        actions.Children.Add(browse);
        actions.Children.Add(use);
        actions.Children.Add(new Button { Content = T("取消", "Cancel"), IsCancel = true });
        layout.Children.Add(entries);
        if (candidates.Count > 0) entries.SelectedIndex = 0;
        Loaded += (_, _) => { if (candidates.Count > 0) entries.Focus(); else browse.Focus(); };
    }
}
