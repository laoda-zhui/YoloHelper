using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace YoloStudio;

internal sealed class GuideWindow : Window
{
    public GuideWindow()
    {
        Title = T("YoloHelper · 操作说明", "YoloHelper · User guide");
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
            Content = T("关闭", "Close"),
            IsCancel = true,
            MinWidth = 82,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);

        var heading = new TextBlock
        {
            Text = T("操作说明", "User guide"),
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

        AddSection(sections, T("部署和检查环境", "Set up and check the environment"),
            T("在「环境部署」点「环境检测」离线检查本机。可通过「查找已有环境」查看 Conda 清单，或手动选择环境里的 python.exe。通过验证后可用于训练和识别。", "Under Environment setup, choose Check environment to check your computer offline. Use Find existing environment to list Conda environments or browse for python.exe. A verified environment can be used for training and prediction."),
            T("需要新装时，确认可写的英文工作目录（默认 C:\\YoloHelper），再点「一键部署环境」。Miniconda、conda-forge 和普通 pip 依赖优先使用清华镜像。PyTorch 下载并校验后，在 yolov8 环境内用 pip 安装。CUDA 不可用时会尝试 CPU。部署页显示安装阶段、下载进度和日志。",
                "For a new installation, choose a writable ASCII workspace (default C:\\YoloHelper), then select Install environment. Miniconda, conda-forge, and standard pip packages use Tsinghua mirrors first. The app verifies PyTorch downloads and installs them with pip in yolov8. It tries CPU if CUDA is unavailable. Watch installation stages, download progress, and the setup log."));

        AddSection(sections, T("语言和更新", "Language and updates"),
            T("点击左下角「设置」打开右侧菜单。在「语言」中选择跟随 Windows、简体中文或 English，选择后自动保存，下次启动时生效。点击「GitHub 项目主页」可打开项目仓库。",
                "Select Settings at the lower left to open the menu on its right. Under Language, choose Follow Windows, 简体中文, or English. Your choice is saved immediately and takes effect the next time you start YoloHelper. Select GitHub project page to open the repository."),
            T("设置菜单显示当前版本。启动时会从 GitHub 检查新版本，也可点「设置 → 检查更新」手动检查。发现新版时会显示更新日志，选择「下载并重启更新」后才安装。更新需要对程序文件夹有写入权限。",
                "The Settings menu shows the installed version. YoloHelper checks GitHub at startup. Select Settings → Check for updates to check manually. If a new release is available, review the notes and select Download and restart to install it. You need write access to the application folder."));

        AddSection(sections, T("标注图片", "Annotate images"),
            T("点「新建项目」，输入名称即可使用矩形框标注。实例分割、关键点和旋转框可在新建时从「高级设置」选择。任务决定导出和训练格式，目标类别在项目内添加。", "Select New project and enter a name to start with bounding boxes. Choose instance segmentation, keypoints, or rotated boxes in Advanced settings when creating the project. The task determines the export and training format. Add categories within the project."),
            T("打开图片或文件夹，在右侧添加目标类别，再在画布上标注。修改会自动保存。无目标的图片可标为负样本，完成后可导出 YOLO 数据集。", "Open images or a folder, add categories on the right, and annotate on the canvas. Edits are saved automatically. Mark images with no targets as negatives. Export a YOLO dataset when finished."),
            T("在图片列表按 Ctrl+单击可增减单张，按 Shift+单击可选中连续范围。点击「移除所选」直接移除，误操作可用「撤回移除」恢复本次运行中最近一批图片及标注。", "Ctrl+click to toggle individual images. Shift+click to select a range. Remove selected takes them out of the project. Undo removal restores the last batch and its annotations from this session."),
            T("在「自动标注」输入提示词（如 公交车=bus），或选用同任务的历史模型或本地权重。分割项目也可框选目标生成轮廓。预览候选后点击「应用所选」，再手动修正。", "Open Auto-label and enter prompts (such as bus), or select a saved model or local weights for the same task. In a segmentation project, draw a box around an object to generate its outline. Preview suggestions, select Apply selected, and refine the annotations by hand."),
            T("A / D 切换图片，N 跳到待标注图片，W / V 切换标注和调整。用滚轮缩放，按住空格拖动画布。Ctrl+Z 撤销，Ctrl+Y 重做。", "Press A / D to switch images, N to jump to an unlabeled image, and W / V to switch between drawing and editing. Scroll to zoom. Hold Space and drag to pan. Ctrl+Z undoes an edit. Ctrl+Y redoes it."));

        AddSection(sections, T("截图添加图片", "Add screenshots"),
            T("先打开标注项目，并让 YoloHelper 保持运行。按 Ctrl+Alt+F 截取鼠标所在显示器的整屏，或按 Ctrl+Alt+S 拖选区域。图片会自动加入当前项目。", "Open an annotation project and keep YoloHelper running. Press Ctrl+Alt+F to capture the whole screen under the pointer, or Ctrl+Alt+S to drag a region. The screenshot is added to the current project."),
            T("也可使用标注页的「截图」菜单。点旁边的「截图热键」可分别改绑。拖选时按 Esc 取消。", "You can also use the Capture menu on the Annotation page. Select Hotkeys to change either shortcut. Press Esc to cancel a region capture."));

        AddSection(sections, T("训练模型和识别图片", "Train a model and predict on an image"),
            T("在「训练模型」选择标注项目和模型大小，确认每个类别有训练样本，并保留足够的图片用于验证。点击「开始训练」，首次使用某个型号会下载权重。完成后可在训练记录中打开结果目录。", "On the Model training page, choose a project and model size. Include samples for each class and enough images for validation. Select Start training. Initial weights are downloaded on first use. Open the run folder after training completes."),
            T("在「图片识别」从训练历史载入模型，或选本地 .pt 权重。打开待识别图片，开始识别后可保存结果图。", "On the Image prediction page, choose a model from training history or browse for local .pt weights. Open an image, run prediction, and save the result image."));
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
