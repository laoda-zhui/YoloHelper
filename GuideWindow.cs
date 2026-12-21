using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace YoloStudio;

internal sealed class GuideWindow : DialogWindow
{
    public GuideWindow()
    {
        Title = T("操作说明", "User guide");
        Width = 680;
        Height = Math.Clamp(SystemParameters.WorkArea.Height - 60, 350, 690);
        MinWidth = 440;
        MinHeight = 350;
        ResizeMode = ResizeMode.CanResize;

        var layout = new DockPanel { Margin = new Thickness(22) };
        Content = layout;

        var close = new Button
        {
            Content = T("关闭", "Close"),
            IsCancel = true,
            MinWidth = 82,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        close.SetResourceReference(StyleProperty, "PrimaryButton");
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);

        var sections = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = sections,
        };
        layout.Children.Add(scroll);
        Loaded += (_, _) => scroll.Focus();

        AddSection(sections, T("快速入门与离线迁移", "Quick start and offline transfer"),
            T("设置 → 常规 → 开始新手教程可跟随高亮练习，按 Esc 或点击「跳过教程」退出。点击常规设置中的外观预览卡片可即时切换主题，也可跟随 Windows。部署页的环境工具可保存健康报告、制作和导入离线包。请一并复制 ZIP 和 .sha256，且只使用可信来源。", "Choose Settings → General → Start guided tour. Follow the highlights or leave with Esc or Skip tour. Select a theme preview in General to switch instantly or follow Windows. Use Environment tools to save a health report or transfer a Conda environment. Copy the ZIP and .sha256 together. Only import trusted packages."));
        AddSection(sections, T("部署和检查环境", "Set up and check the environment"),
            T("在「环境部署」点「环境检测」离线检查本机。可通过「查找已有环境」查看 Conda 清单，或手动选择环境里的 python.exe。通过验证后可用于训练和识别。", "Under Environment setup, choose Check environment to check your computer offline. Use Find existing environment to list Conda environments or browse for python.exe. A verified environment can be used for training and prediction."),
            T("全部通过后，环境未变化时启动可复用 7 天内的结果。部署页显示上次检测时间，点击「环境检测」可随时完整复查。", "Startup reuses successful results for up to 7 days if the environment is unchanged. See the last check time in Environment setup or select Check environment to retest now."),
            T("在「检测模型兼容性」查看当前设备的 YOLOv8、YOLO11、YOLO26 检测结果。检查使用 n 规格的模拟训练数据，不下载权重。悬停查看详情，勾选 CPU 可查看 CPU 结果。", "Detection compatibility shows YOLOv8, YOLO11 and YOLO26 checks on the selected device. Tests use synthetic inputs and n models without downloading weights. Hover for details or select CPU to see CPU results."),
            T("版本过旧或缺少组件时，根据提示更新或修复内置环境。自行安装的环境会保留，选择「部署兼容环境」后，程序将在验证成功后切换。", "Update or repair managed environments when prompted. Set up compatible environment keeps external installations unchanged and switches after verification."),
            T("需要新装时，确认可写的英文工作目录（默认 C:\\YoloHelper），再点「一键部署环境」。Miniconda、conda-forge 和普通 pip 依赖优先使用清华镜像。PyTorch 下载并校验后，在 yolohelper 环境内用 pip 安装，旧版可继续使用 yolov8。CUDA 不可用时会尝试 CPU。部署页显示安装阶段、下载进度和日志。",
                "For a new installation, choose a writable ASCII workspace (default C:\\YoloHelper), then select Install environment. Miniconda, conda-forge, and standard pip packages use Tsinghua mirrors first. The app verifies PyTorch downloads and installs them with pip in yolohelper. Existing yolov8 environments remain usable. It tries CPU if CUDA is unavailable. Watch installation stages, download progress, and the setup log."));

        AddSection(sections, T("语言和更新", "Language and updates"),
            T("点击左下角齿轮，再点菜单里的「设置」。在「常规」中选择应用语言，选择后自动保存，重启生效。在「关于」可以查看版本并打开 GitHub 项目主页。",
                "Select the gear at the lower left, then Settings. Choose the app language under General. It is saved immediately and applied on restart. Open About to see the version and visit the GitHub project page."),
            T("在「环境部署」右上角或齿轮菜单中点击「下载中心」，可获取最新版安装包和便携版。想把网址发给别人，可在「设置 → 更新」点击「复制网址」。",
                "Open Download center at the top right of Environment setup or in the gear menu for the latest installer and portable ZIP. To share the address, go to Settings → Updates and choose Copy link."),
            T("启动时优先从 update.huchengrui.me 检查更新，失败时自动切换到 GitHub。手动更新时点击「检查更新」，查看日志后点「下载并重启更新」。安装需要对程序目录有写入权限。",
                "YoloHelper checks update.huchengrui.me on startup and falls back to GitHub. Choose Check for updates to review release notes, then Download and restart. The app folder must be writable."),
            T("如果更新提示其他 YoloHelper 窗口正在运行，请关闭多开的旧版窗口后重试。",
                "If an update reports that another YoloHelper window is running, close the extra windows from older versions and retry."));

        AddSection(sections, T("任务栏通知区域", "Windows notification area"),
            T("运行时，YoloHelper 图标出现在任务栏右侧的通知区域，也可能收在上箭头里。左键恢复窗口，右键可选择「打开 YoloHelper」或「退出 YoloHelper」。再次运行程序会切回已打开的窗口。",
                "While YoloHelper is running, its icon appears in the Windows notification area and may be under the arrow for hidden icons. Left-click to restore the window. Right-click for Open YoloHelper or Exit YoloHelper. Launching again brings the existing window forward."));

        AddSection(sections, T("反馈与建议", "Feedback & suggestions"),
            T("从齿轮菜单或「设置 → 关于」打开「反馈与建议」，点「在应用内填写问卷」。如果已填写描述，问卷会预填反馈类型和草稿。可以在问卷中修改内容、选填联系方式，再提交。也可点「打开 GitHub」，登录后提交公开反馈。",
                "Open Feedback & suggestions from the gear menu or Settings → About, then select Fill in app. If you entered a description, the form prefills the feedback type and draft. You can edit the form, add optional contact details, and submit. Select Open GitHub and sign in to post publicly."),
            T("环境部署失败时可从错误弹窗进入。日志默认不附带。如需附带，请在打开问卷前勾选，并检查草稿是否有私人信息。",
                "The environment setup error dialog also opens feedback. The setup log is excluded by default. To include it, select the option before opening the form and review the draft for private information."));

        AddSection(sections, T("项目管理", "Manage projects"),
            T("点击左侧「项目」，可新建项目、查看完整路径、进入标注或训练，或直接打开项目文件和图片、训练、识别目录。新项目的中文名称会转换为拼音目录，界面保留原名称。",
                "Select Projects in the sidebar to create a project, view its path, open annotation or training, and browse its files, images, and results. New folders use Pinyin for Chinese project names. The app displays the original names."),
            T("在左栏选中项目，中间列会显示该项目的已训练模型数量和列表。选中模型后，可在右侧查看详情、用于识别、查看训练报告、打开训练目录或删除该次训练记录。再次点击当前模型可返回项目详情。",
                "Select a project on the left to see its trained model count and list in the middle. Select a model to see its details, use it for prediction, view its report, open its training folder, or delete its training run. Select the current model again to return to project details."),
            T("选中项目后点击「删除项目」。核对弹窗中的项目名称和路径，再点击「永久删除」。项目目录里的标注、图片副本和输出会一并删除。",
                "To delete a project, select it and click Delete project. Check its name and path, then click Delete permanently to remove the project folder and its contents."));

        AddSection(sections, T("存储与备份", "Storage and backup"),
            T("右键项目可直接打开「备份与恢复」。在「存储管理」查看用量和设置清理周期。识别结果默认永久保留。可手动清理旧版自动单图结果，或设置启动时清理超过 7 天或 30 天的记录。手动导出保留。在弹窗列表中选择要备份的项目，完成后可继续选择其他项目。将 ZIP 复制到另一台电脑后，选择「从备份恢复」。同名项目会自动编号。只恢复可信的备份。",
              "Right-click a project for Backup and restore. Select Storage to view usage and retention settings. Legacy automatic image results can be cleared manually or after 7 or 30 days at startup. The default is keep forever. Manual exports are retained. Switch projects in the dialog to make successive backups. Transfer the ZIP and choose Restore backup. Name conflicts use a suffix. Restore trusted archives only."));
        AddSection(sections, T("标注图片", "Annotate images"),
            T("点「新建项目」，输入名称即可使用矩形框标注。实例分割、关键点和旋转框可在新建时从「高级设置」选择。任务决定导出和训练格式，目标类别在项目内添加。", "Select New project and enter a name to start with bounding boxes. Choose instance segmentation, keypoints, or rotated boxes in Advanced settings when creating the project. The task determines the export and training format. Add categories within the project."),
            T("打开图片或文件夹，在右侧添加目标类别，再在画布上标注。修改会自动保存。无目标的图片可标为负样本。完成后点「导出数据集」，以 YOLO 格式保存图片和标注。", "Open images or a folder, add categories on the right, and annotate on the canvas. Edits are saved automatically. Mark images with no targets as negatives. Select Export dataset to save the images and labels in YOLO format."),
            T("点击「导入数据集」，选择之前由 YoloHelper 导出且任务匹配的目录。确认后会显示导入进度。成功后，数据集整目录会移入当前项目，原位置的文件夹会消失。",
                "Select Import dataset and choose a previous YoloHelper export for the same task. The app shows import progress after confirmation. On success, the entire folder moves into the current project."),
            T("数据集导入或导出成功后，提示会在主界面中央显示，约 4 秒后自动消失。图片数量和目录可在窗口底部查看。",
                "After a successful dataset import or export, a notification appears in the center of the main view and dismisses itself after about 4 seconds. See image counts and paths at the bottom of the window."),
            T("图片按「待标注」和「已标注」分组，负样本也归入「已标注」。Ctrl+单击可增减单张，Shift+单击可选中连续范围。按 Delete 移除所选图片，用「撤回移除」恢复。在画布上按 Delete 优先删除选中的标注，未选中标注时移除当前图片。",
                "The image list separates unlabeled and labeled images. Negative samples appear under Labeled. Ctrl+click toggles individual images and Shift+click selects a range. Press Delete to remove selected images and use Undo removal to restore them. On the canvas, Delete removes the selected annotation or, if none is selected, the current image."),
            T("在「自动标注」中选择「划线选中目标」，点击「加载模型」可查看进度和日志。模型就绪后点「开始划线」，在物体表面划一小段。松开后检查候选框或轮廓，再点「应用所选」。还可使用文字提示或同任务的 YOLO 权重，分割项目也支持框选。",
                "Choose Mark an object with a stroke under Auto-label. Select Load model to see progress and logs. Once ready, select Start marking objects, then draw a short line inside the object. Review the suggested box or outline and select Apply selected. Text prompts, task-specific YOLO weights, and box prompts for segmentation are also available."),
            T("矩形框项目中，拖动画布空白处可画框，点击已有框或右侧条目可显示调整手柄。拖框移动，拖手柄改变大小。要从已有框内画新框，按住 Shift 拖动。",
                "For bounding boxes, drag from empty space to draw. Click a box or its list entry to show the handles. Drag the box to move it or a handle to resize it. Hold Shift to draw inside another box."),
            T("划线与框选共用已加载的模型。批量任务可点击「选择图片」搜索、预览和勾选，按住 Shift 连选。", "Stroke and box prompts reuse the loaded model. Use Choose images for search and preview. Shift-click checkboxes for a range."),
            T("「标注工具」支持批量预标注、视频抽帧、批量改类和恢复最近 10 次保存前的标注。候选确认后才保存，切换项目会清空待审核候选。", "Label tools supports batch pre-labeling, video frame extraction, class replacement and restoring the last 10 snapshots. Confirm suggestions to save them before switching projects."),
            T("C 复制上一张同尺寸图片的标注到待标注图片，1–9 切换类别。", "C copies labels from the previous same-size image to a pending image. Press 1–9 to select a class."),
            T("A / D 切换图片，N 跳到待标注图片。其它标注任务使用 W / V 切换工具。滚轮缩放，空格拖动画布。Ctrl+Z 撤销，Ctrl+Y 重做。",
                "Use A / D to switch images or N to jump to an unlabeled image. W / V switch tools for other annotation tasks. Scroll to zoom and hold Space to pan. Ctrl+Z undoes an edit. Ctrl+Y redoes it."));

        AddSection(sections, T("截图添加图片", "Add screenshots"),
            T("先打开标注项目，并让 YoloHelper 保持运行。按 Ctrl+Alt+F 截取鼠标所在显示器的整屏，或按 Ctrl+Alt+S 拖选区域。图片会自动加入当前项目。", "Open an annotation project and keep YoloHelper running. Press Ctrl+Alt+F to capture the whole screen under the pointer, or Ctrl+Alt+S to drag a region. The screenshot is added to the current project."),
            T("也可使用标注页的「截图」菜单。点旁边的「截图热键」可分别改绑。拖选时按 Esc 取消。", "You can also use the Capture menu on the Annotation page. Select Hotkeys to change either shortcut. Press Esc to cancel a region capture."));

        AddSection(sections, T("训练模型和识别图片", "Train a model and predict on an image"),
            T("在「训练模型」选择项目、模型版本和大小。矩形检测支持 YOLOv8、YOLO11 和 YOLO26。点击「下载权重」仅下载当前规格，也可在首次训练时确认下载。", "Choose a project, model family and size. Detection supports YOLOv8, YOLO11 and YOLO26. Download only the selected weights now or confirm on first use."),
            T("训练参数默认展开。起步建议会随已准备的图片数量、模型大小和计算设备变化。将鼠标移到「?」上查看参数含义，再按需要填写。",
                "Training parameters are expanded by default. Suggested values depend on the number of prepared images, model size, and compute device. Hover over a question mark for an explanation, then enter the values you want to use."),
            T("点击星星收藏，勾选「只看收藏」筛选。右键模型可操作，拖动模型排序，拖动竖线调宽。详情页可设为最佳，在备注区编辑名称和备注。选择「模型对比」对照两次训练的曲线和末轮指标，或在同一张图上测试两个模型。", "Star models and filter favorites. Right-click for actions, drag to reorder, or drag dividers to resize. Mark it best in Details or edit the name and notes in Notes. Compare models overlays curves, shows final metrics and tests two models on one image."),
            T("在项目旁点击「数据集检查」查看图片问题和类别分布。点「去处理问题」，用 A、D 切换问题，点图片名切换对照图。红色错误必须修复。橙色提醒可点「忽略此项」，在报告的「已忽略」中恢复。改完点「重新检查」。新训练前自动检查，建议复核项可跳过，需修复项会阻止训练。", "Use Check dataset next to the project to inspect images and class counts. Select Resolve issues. Use A/D to switch issues and the image buttons to compare. Red errors require fixes. Ignore orange warnings individually and restore them under Ignored. Select Recheck after editing. New training runs check automatically. Only required fixes block training."),
            T("训练配置右上角的「数据增强」可选轻度、强度较高、关闭或自定义。建议先用 YOLO 默认作对照。设置按项目保存，原图不变。", "Use Augmentation in Training setup to choose Light, Strong, Off or Custom. Try YOLO default as a baseline. Settings apply per project across sessions. Original files stay unchanged."),
            T("拖动数据增强滑块对比原图和示例，可换用项目图片。概率滑块演示触发效果，点「随机预览」按概率重新采样。", "Adjust sliders to compare the original and preview, or use a project image. Probability sliders demonstrate the effect. Resample draws a random example."),
            T("在高级设置中可选择已有权重新建训练、调整优化器、学习率和提前停止轮数。中断后可用断点续训恢复原数据集和优化器。", "Advanced settings lets you start from weights, tune the optimizer, learning rate and patience. Resume training restores the original dataset and optimizer after interruption."),
            T("首轮验证后显示实时曲线，可切换到训练日志。剩余时间按最近最多五轮估算，硬件占用为整机数据。", "Live charts appear after the first validation. Switch to the log for details. ETA uses up to five recent epochs. Hardware usage is system-wide."),
            T("训练完成后点击「查看训练报告」看验证指标和逐轮曲线。在「图片识别」选中历史模型后也可以打开该次训练报告。效果不理想时，可在历史模型旁点「删除模型」，确认后删除该次训练的权重、报告、日志和数据集副本。", "After training, select View training report to see validation metrics and per-epoch curves. On the Image prediction page, you can open the report for a model selected from history. To remove an unsuccessful run, select Delete model beside model history and confirm. This removes the run's weights, report, log, and dataset copy."),
            T("点「导出 ONNX」选择训练结果或本地 .pt 权重，保存 640 × 640 输入的 ONNX 文件。", "Select Export ONNX to save a training result or local .pt weights as an ONNX file with a 640 × 640 input."),
            T("在「图片识别」从训练历史载入模型，或选本地 .pt 和 Ultralytics ONNX 模型。单张图片可直接识别。视频、文件夹、窗口和摄像头在「更多识别」中，默认仅预览。通过「识别结果」保存图片和报告。视频或文件夹可提前勾选保存完整结果，事后导出需重新识别。视频导出为无声 MP4。", "On the Image prediction page, choose a model from training history or browse for .pt or Ultralytics ONNX models. Use More modes for videos, image folders, windows and cameras. Preview is the default. Save images and reports from Results. Enable saving before a video or folder run to avoid rerunning it. MP4 output has no audio."),
            T("打开「窗口实时识别」，点「目标窗口」旁的鼠标图标在屏幕上选窗口。点「选择识别区域」后，在完整预览中拖框。无法获取完整画面时，点击目标窗口或「直接预览可见部分」。",
                "In Live window prediction, use the mouse icon to pick a target. To limit recognition to part of it, choose Select region, then draw a box on the full preview. If unavailable, click the target or Preview visible area."),
            T("设置动作时，从所选权重的类别中选择，或选「所有类别」。鼠标点击会短暂移到检测中心，然后立即恢复到原位置。点「录入按键」可直接按单键或组合键。开始后只识别可见部分，目标在后台时暂停动作。按 Ctrl+Alt+F12 停止。",
                "Choose a class from the selected weights or All classes. A mouse click briefly moves to the detection center, then immediately restores the original pointer position. Use Record keys to enter a key or combination. Prediction uses visible areas. Actions pause in the background. Press Ctrl+Alt+F12 to stop."),
            T("选择自动左键或右键点击后，可勾选默认关闭的「避免鼠标冲突」。移动鼠标、滚动或按住鼠标键时会跳过自动点击，鼠标空闲约 350 毫秒后恢复触发。识别预览会继续更新。",
                "Choose an automatic left or right click to see the optional Avoid mouse conflicts checkbox. It is off by default. When enabled, automatic clicks pause while you move the mouse, scroll, or hold a mouse button. They can trigger again after about 350 ms of idle time. The detection preview continues to update."),
            T("窗口实时识别的「停止」和「继续」共用一个按键位置，会随状态切换。停止后点「继续」可沿用本次设置，包括「避免鼠标冲突」。", "Live window prediction uses one button that switches between Stop and Resume. After stopping, select Resume to reuse the current settings, including Avoid mouse conflicts."));

        AddSection(sections, T("摄像头实时识别", "Live camera prediction"),
            T("在「图片识别」选择模型并打开「摄像头实时识别」。选择摄像头和置信度，再点「开始识别」。置信度默认为 0.40，范围是 0 到 1。",
                "Choose a model on the Image prediction page and open Live camera prediction. Select a camera and confidence threshold, then select Start prediction. The threshold ranges from 0 to 1 and defaults to 0.40."),
            T("插入新设备后点「刷新」。识别中可直接切换摄像头，沿用模型和置信度。点击「停止」或离开识别页会释放摄像头，回来后可用上次设置继续。",
                "Select Refresh after connecting a new device. Switch cameras during prediction while keeping the model and confidence threshold. Stopping or leaving the page releases the camera. Resume to reuse the same settings."));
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
