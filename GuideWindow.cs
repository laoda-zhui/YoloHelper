using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace YoloStudio;

internal sealed class GuideWindow : Window
{
    public GuideWindow()
    {
        Title = "YoloHelper · 操作说明";
        Width = 680;
        Height = Math.Clamp(SystemParameters.WorkArea.Height - 60, 350, 690);
        MinWidth = 440;
        MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Canvas");

        var layout = new DockPanel { Margin = new Thickness(20) };
        Content = layout;

        var close = new Button
        {
            Content = "关闭",
            IsCancel = true,
            MinWidth = 82,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);

        var heading = new TextBlock
        {
            Text = "操作说明",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 14),
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);

        var sections = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = sections,
        };
        layout.Children.Add(scroll);
        Loaded += (_, _) => scroll.Focus();

        AddSection(sections, "部署和检查环境",
            "在「环境部署」点「环境检测」离线检查本机。可通过「查找已有环境」查看 Conda 清单，或手动选择环境里的 python.exe。通过验证后可用于训练和识别。",
            "需要新装时，确认可写的英文工作目录（默认 C:\\YoloHelper），再点「一键部署环境」。安装需要联网。Miniconda、conda-forge 和普通 pip 依赖优先使用清华镜像，失败后尝试各自的官方源。PyTorch 从官方渠道获取。安装进度与失败原因会显示在部署日志中。");

        AddSection(sections, "检查软件更新",
            "启动时会从 GitHub 检查新版本。也可点左下角「检查更新」手动检查。发现新版时会显示更新日志，选择「下载并重启更新」后才安装。更新需要对程序文件夹有写入权限。");

        AddSection(sections, "标注图片",
            "点「新建项目」，输入名称即可使用矩形框标注。实例分割、关键点和旋转框可在新建时从「高级设置」选择。任务决定导出和训练格式，目标类别在项目内添加。",
            "打开图片或文件夹，在右侧添加目标类别，再在画布上标注。修改会自动保存。无目标的图片可标为负样本，完成后可导出 YOLO 数据集。",
            "在图片列表按 Ctrl+单击可增减单张，按 Shift+单击可选中连续范围。点击「移除所选」直接移除，误操作可用「撤回移除」恢复本次运行中最近一批图片及标注。",
            "在「自动标注」输入提示词（如 公交车=bus），或选用同任务的历史模型或本地权重。分割项目也可框选目标生成轮廓。预览候选后点击「应用所选」，再手动修正。",
            "A / D 切换图片，N 跳到待标注图片，W / V 切换标注和调整。用滚轮缩放，按住空格拖动画布。Ctrl+Z 撤销，Ctrl+Y 重做。");

        AddSection(sections, "截图添加图片",
            "先打开标注项目，并让 YoloHelper 保持运行。按 Ctrl+Alt+F 截取鼠标所在显示器的整屏，或按 Ctrl+Alt+S 拖选区域。图片会自动加入当前项目。",
            "也可使用标注页的「截图」菜单。点旁边的「截图热键」可分别改绑。拖选时按 Esc 取消。");

        AddSection(sections, "训练模型和识别图片",
            "在「训练模型」选择标注项目和模型大小，确认每个类别有训练样本，并保留足够的图片用于验证。点击「开始训练」，首次使用某个型号会下载权重。完成后可在训练记录中打开结果目录。",
            "在「图片识别」从训练历史载入模型，或选本地 .pt 权重。打开待识别图片，开始识别后可保存结果图。");
    }

    private static void AddSection(Panel parent, string title, params string[] paragraphs)
    {
        var contents = new StackPanel();
        var heading = new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        contents.Children.Add(heading);
        foreach (var paragraph in paragraphs)
        {
            var text = new TextBlock { Text = paragraph, Margin = new Thickness(0, 7, 0, 0), TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(StyleProperty, "Hint");
            contents.Children.Add(text);
        }

        var card = new Border { Child = contents, Margin = new Thickness(0, 0, 8, 8) };
        card.SetResourceReference(StyleProperty, "Card");
        parent.Children.Add(card);
    }
}
