using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace YoloStudio;

internal sealed class DatasetImportDialog : Window
{
    public DatasetImportDialog(string projectName, string sourcePath, string destinationPath)
    {
        Title = T("导入并移动数据集", "Import and move dataset");
        Width = 580;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Canvas");

        var layout = new DockPanel { Margin = new Thickness(24) };
        Content = layout;
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        var cancel = new Button
        {
            Content = T("取消", "Cancel"),
            IsDefault = true,
            IsCancel = true,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var confirm = new Button { Content = T("导入并移动", "Import and move") };
        confirm.SetResourceReference(StyleProperty, "PrimaryButton");
        confirm.Click += (_, _) => DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);

        var details = new StackPanel();
        layout.Children.Add(new ScrollViewer
        {
            Content = details,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        var heading = new TextBlock
        {
            Text = projectName,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        details.Children.Add(heading);
        details.Children.Add(new TextBlock
        {
            Text = T("导入成功后，整个数据集会移入项目目录，原位置将不再保留该文件夹。",
                "After import, the entire dataset will move into the project folder and the original folder will no longer be there."),
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 7),
        });
        details.Children.Add(new TextBlock
        {
            Text = T("如果同一张图片已在项目中标注，将保留项目现有标注。",
                "If an image already has labels in this project, those labels will be kept."),
            TextWrapping = TextWrapping.Wrap,
        });
        AddPath(T("原数据集目录", "Original dataset folder"), sourcePath);
        AddPath(T("移动到", "Move to"), destinationPath);
        Loaded += (_, _) => cancel.Focus();

        void AddPath(string name, string value)
        {
            var path = new TextBox
            {
                Text = value,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            };
            AutomationProperties.SetName(path, name);
            details.Children.Add(new Label
            {
                Content = name,
                Target = path,
                Padding = new Thickness(0, 0, 0, 4),
                Margin = new Thickness(0, 13, 0, 0),
            });
            details.Children.Add(path);
        }
    }
}
