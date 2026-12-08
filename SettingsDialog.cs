using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class SettingsDialog : Window
{
    private readonly StudioSettings settings;
    private readonly ComboBox language = new();
    private readonly TextBlock languageStatus = new();
    public bool CheckUpdates { get; private set; }

    public SettingsDialog(StudioSettings settings)
    {
        this.settings = settings;
        Title = T("YoloHelper 设置", "YoloHelper Settings");
        Icon = Application.Current.MainWindow?.Icon;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Canvas");

        var layout = new StackPanel { Margin = new Thickness(18) };
        Content = layout;

        var languageTitle = T("语言", "Language");
        var languageSection = AddSection(layout, languageTitle);
        var languageRow = new DockPanel();
        var apply = new Button { Content = T("保存", "Save"), Margin = new Thickness(8, 0, 0, 0) };
        apply.SetResourceReference(StyleProperty, "PrimaryButton");
        DockPanel.SetDock(apply, Dock.Right);
        languageRow.Children.Add(apply);
        AutomationProperties.SetName(language, languageTitle);
        language.SelectedValuePath = nameof(ComboBoxItem.Tag);
        language.Items.Add(new ComboBoxItem { Content = T("跟随 Windows", "Follow Windows"), Tag = UiLanguage.Windows });
        language.Items.Add(new ComboBoxItem { Content = "简体中文", Tag = UiLanguage.Chinese });
        language.Items.Add(new ComboBoxItem { Content = "English", Tag = UiLanguage.English });
        language.SelectedValue = Enum.IsDefined(settings.Language) ? settings.Language : UiLanguage.Windows;
        languageRow.Children.Add(language);
        languageSection.Children.Add(languageRow);
        languageStatus.Margin = new Thickness(0, 8, 0, 0);
        languageStatus.SetResourceReference(StyleProperty, "Hint");
        languageStatus.Text = T("默认使用 Windows 显示语言。更改将在下次启动时生效。",
            "Defaults to your Windows display language. Changes apply the next time YoloHelper starts.");
        AutomationProperties.SetLiveSetting(languageStatus, AutomationLiveSetting.Polite);
        languageSection.Children.Add(languageStatus);
        apply.Click += (_, _) => SaveLanguage();

        var updateSection = AddSection(layout, T("软件更新", "Software updates"));
        var version = new TextBlock { Text = T($"当前版本 v{UpdateService.CurrentVersion}", $"Installed version v{UpdateService.CurrentVersion}") };
        version.SetResourceReference(StyleProperty, "Hint");
        updateSection.Children.Add(version);
        var check = new Button
        {
            Content = T("检查更新", "Check for updates"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };
        check.Click += (_, _) =>
        {
            CheckUpdates = true;
            DialogResult = true;
        };
        updateSection.Children.Add(check);

        var aboutSection = AddSection(layout, T("关于 YoloHelper", "About YoloHelper"));
        var description = new TextBlock { Text = T("YOLOv8 环境部署、图片标注、模型训练和识别工具。",
            "A Windows tool for YOLOv8 setup, image annotation, model training, and prediction.") };
        description.SetResourceReference(StyleProperty, "Hint");
        aboutSection.Children.Add(description);
        var link = new Button
        {
            Content = T("打开 GitHub 项目主页", "Open the project on GitHub"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };
        link.Click += (_, _) =>
        {
            try
            {
                using var browser = Process.Start(new ProcessStartInfo("https://github.com/laoda-zhui/YoloHelper") { UseShellExecute = true });
            }
            catch (Exception error)
            {
                MessageBox.Show(this, T($"无法打开项目主页。\n{error.Message}", $"Could not open the project page.\n{error.Message}"),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        aboutSection.Children.Add(link);

        layout.Children.Add(new Button { Content = T("关闭", "Close"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right });
    }

    private void SaveLanguage()
    {
        if (language.SelectedValue is not UiLanguage preference) return;
        var previous = settings.Language;
        settings.Language = preference;
        try
        {
            settings.Save();
            languageStatus.Text = T("语言偏好已保存，重启 YoloHelper 后生效。",
                "Language preference saved. Restart YoloHelper to apply it.");
        }
        catch (Exception error)
        {
            settings.Language = previous;
            languageStatus.Text = T($"未能保存语言偏好。{error.Message}", $"Could not save your language preference. {error.Message}");
        }
    }

    private static StackPanel AddSection(Panel parent, string title)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8) });
        var card = new Border { Child = panel, Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12) };
        card.SetResourceReference(StyleProperty, "Card");
        parent.Children.Add(card);
        return panel;
    }
}
