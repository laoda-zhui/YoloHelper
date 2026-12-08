using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace YoloStudio;

internal sealed class DeleteProjectDialog : Window
{
    public DeleteProjectDialog(string projectName, string projectPath)
    {
        Title = T("删除项目", "Delete project");
        Width = 500;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var layout = new DockPanel { Margin = new Thickness(24) };
        Content = layout;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        var cancel = new Button
        {
            Content = T("取消", "Cancel"),
            IsDefault = true,
            IsCancel = true,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var delete = new Button
        {
            Content = T("永久删除", "Delete permanently"),
            Background = Brushes.Firebrick,
            BorderBrush = Brushes.Firebrick,
        };
        delete.SetResourceReference(StyleProperty, "PrimaryButton");
        delete.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(delete);

        var main = new StackPanel();
        layout.Children.Add(new ScrollViewer
        {
            Content = main,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        main.Children.Add(new TextBlock
        {
            Text = projectName,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });
        main.Children.Add(new TextBlock
        {
            Text = T(
                "此项目及目录内的文件将被永久删除，包括标注、图片副本和保存在项目目录中的训练与识别结果。此操作无法撤销。",
                "This permanently deletes the project folder, including annotations, imported image copies, and any training and prediction results stored there. This action cannot be undone."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });
        var path = new TextBox
        {
            Text = projectPath,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
        };
        main.Children.Add(new Label
        {
            Content = T("项目路径", "Project path"),
            Target = path,
            Padding = new Thickness(0, 0, 0, 4),
        });
        main.Children.Add(path);
        Loaded += (_, _) => cancel.Focus();
    }
}
