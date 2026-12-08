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
            T("点击左下角齿轮，再点菜单里的「设置」。在「常规」中选择应用语言，选择后自动保存，重启生效。在「关于」可以查看版本并打开 GitHub 项目主页。",
                "Select the gear at the lower left, then Settings. Choose the app language under General. It is saved immediately and applied on restart. Open About to see the version and visit the GitHub project page."),
            T("启动时优先从 Gitee 检查更新，必要时改用 GitHub。也可以点齿轮菜单或设置页中的「检查更新」。发现新版时可查看更新日志，再选择是否下载并重启。安装更新需要对程序文件夹有写入权限。",
                "YoloHelper checks Gitee first at startup and uses GitHub when needed. To check manually, choose Check for updates in the gear menu or on the settings page. Review the release notes before choosing whether to download and restart. Installing an update requires write access to the application folder."));

        AddSection(sections, T("项目管理", "Manage projects"),
            T("点击左侧「项目」，可新建项目、查看完整路径、进入标注或训练，或直接打开项目文件和图片、训练、识别目录。新项目的中文名称会转换为拼音目录，界面保留原名称。",
                "Select Projects in the sidebar to create a project, view its path, open annotation or training, and browse its files, images, and results. New folders use Pinyin for Chinese project names. The app displays the original names."),
            T("选中项目后点击「删除项目」。核对弹窗中的项目名称和路径，再点击「永久删除」。项目目录里的标注、图片副本和输出会一并删除。",
                "To delete a project, select it and click Delete project. Check its name and path, then click Delete permanently to remove the project folder and its contents."));

        AddSection(sections, T("标注图片", "Annotate images"),
            T("点「新建项目」，输入名称即可使用矩形框标注。实例分割、关键点和旋转框可在新建时从「高级设置」选择。任务决定导出和训练格式，目标类别在项目内添加。", "Select New project and enter a name to start with bounding boxes. Choose instance segmentation, keypoints, or rotated boxes in Advanced settings when creating the project. The task determines the export and training format. Add categories within the project."),
            T("打开图片或文件夹，在右侧添加目标类别，再在画布上标注。修改会自动保存。无目标的图片可标为负样本，完成后可导出 YOLO 数据集。", "Open images or a folder, add categories on the right, and annotate on the canvas. Edits are saved automatically. Mark images with no targets as negatives. Export a YOLO dataset when finished."),
            T("点击「导入数据集」，选择之前由 YoloHelper 导出且任务匹配的目录。确认后会显示导入进度。成功后，数据集整目录会移入当前项目，原位置的文件夹会消失。",
                "Select Import dataset and choose a previous YoloHelper export for the same task. The app shows import progress after confirmation. On success, the entire folder moves into the current project."),
            T("图片按「待标注」和「已标注」分组，负样本也归入「已标注」。Ctrl+单击可增减单张，Shift+单击可选中连续范围。用「移除所选」移出图片，用「撤回移除」恢复。",
                "The image list separates unlabeled and labeled images. Negative samples appear under Labeled. Ctrl+click toggles individual images and Shift+click selects a range. Use Remove selected to remove images and Undo removal to restore them."),
            T("矩形框检测和实例分割项目可在「自动标注」中选择「划线选中目标」。选择类别，在物体表面划一小段，松开后检查候选框或轮廓，再点「应用所选」。还可以用文字提示或同任务的 YOLO 权重，分割项目也支持框选。",
                "In detection and instance segmentation projects, choose Mark an object with a stroke under Auto-label. Pick the class, draw a short line inside the object, and release. Review the proposed box or outline and select Apply selected. Text prompts, task-specific YOLO weights, and box prompts for segmentation are also available."),
            T("矩形框项目中，拖动画布空白处可画框，点击已有框或右侧条目可显示调整手柄。拖框移动，拖手柄改变大小。要从已有框内画新框，按住 Shift 拖动。",
                "For bounding boxes, drag from empty space to draw. Click a box or its list entry to show the handles. Drag the box to move it or a handle to resize it. Hold Shift to draw inside another box."),
            T("A / D 切换图片，N 跳到待标注图片。其它标注任务使用 W / V 切换工具。滚轮缩放，空格拖动画布。Ctrl+Z 撤销，Ctrl+Y 重做。",
                "Use A / D to switch images or N to jump to an unlabeled image. W / V switch tools for other annotation tasks. Scroll to zoom and hold Space to pan. Ctrl+Z undoes an edit. Ctrl+Y redoes it."));

        AddSection(sections, T("截图添加图片", "Add screenshots"),
            T("先打开标注项目，并让 YoloHelper 保持运行。按 Ctrl+Alt+F 截取鼠标所在显示器的整屏，或按 Ctrl+Alt+S 拖选区域。图片会自动加入当前项目。", "Open an annotation project and keep YoloHelper running. Press Ctrl+Alt+F to capture the whole screen under the pointer, or Ctrl+Alt+S to drag a region. The screenshot is added to the current project."),
            T("也可使用标注页的「截图」菜单。点旁边的「截图热键」可分别改绑。拖选时按 Esc 取消。", "You can also use the Capture menu on the Annotation page. Select Hotkeys to change either shortcut. Press Esc to cancel a region capture."));

        AddSection(sections, T("训练模型和识别图片", "Train a model and predict on an image"),
            T("在「训练模型」选择标注项目和模型大小，确认每个类别有训练样本，并保留足够的图片用于验证。点击「开始训练」，首次使用某个型号会下载权重。完成后可在训练记录中打开结果目录。", "On the Model training page, choose a project and model size. Include samples for each class and enough images for validation. Select Start training. Initial weights are downloaded on first use. Open the run folder after training completes."),
            T("训练参数默认展开。起步建议会随已准备的图片数量、模型大小和计算设备变化。将鼠标移到「?」上查看参数含义，再按需要填写。",
                "Training parameters are expanded by default. Suggested values depend on the number of prepared images, model size, and compute device. Hover over a question mark for an explanation, then enter the values you want to use."),
            T("点「导出 ONNX」选择训练结果或本地 .pt 权重，保存 640 × 640 输入的 ONNX 文件。", "Select Export ONNX to save a training result or local .pt weights as an ONNX file with a 640 × 640 input."),
            T("在「图片识别」从训练历史载入模型，或选本地 .pt 权重。打开待识别图片，开始识别后可保存结果图。", "On the Image prediction page, choose a model from training history or browse for local .pt weights. Open an image, run prediction, and save the result image."),
            T("点「窗口实时识别」，选择目标窗口。开始后让目标窗口处于前台并保持完整可见。可配置匹配类别后的鼠标或按键动作。按 Ctrl+Alt+F12 停止。",
                "Select Live window prediction and choose a target. After starting, keep the target in the foreground and fully visible. You can configure a mouse or key action for a matching class. Press Ctrl+Alt+F12 to stop."));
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
