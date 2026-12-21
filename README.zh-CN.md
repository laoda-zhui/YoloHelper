# YoloHelper

[简体中文](README.zh-CN.md) · [English](README.en.md)

YoloHelper 是一个 Windows 图形化工具，支持部署 YOLO 环境、标注图片、导出数据集、训练模型、导出 ONNX，以及运行图片、窗口和摄像头识别。项目、截图、训练结果和权重缓存在应用内选择的工作目录下。支持 Windows 10 22H2 / LTSC 2021 x64 和 Windows 11 x64。

[下载 Windows x64 安装包和便携版](https://update.huchengrui.me/) · [GitHub 正式版](https://github.com/laoda-zhui/YoloHelper/releases/latest) · [查看使用说明](USER_GUIDE.md)

在「环境部署」右上角或左下角齿轮菜单中点「下载中心」即可访问 [update.huchengrui.me](https://update.huchengrui.me/)。要分享给其他人，可到「设置 → 更新」点「复制网址」。

## 快速开始

- **安装版**。运行 `YoloHelper-…-win-x64-setup.exe`。默认安装到 `%LOCALAPPDATA%\Programs\YoloHelper`，无需管理员权限。安装时默认创建桌面快捷方式，也会在开始菜单添加入口。软件目录中的 `Uninstall YoloHelper` 默认保留项目，也可选择同时删除项目、数据集和训练模型。[卸载说明](USER_GUIDE.md#卸载)
- **便携版**。完整解压 `YoloHelper-…-win-x64.zip` 后运行 `YoloHelper\YoloHelper.exe`。安装包和便携版均内置 Ultralytics 源码包，其他依赖仍需联网或提前准备。矩形检测可选 YOLOv8、YOLO11 或 YOLO26，仅下载所选规格的权重。

[环境部署](#环境部署) · [项目管理](#项目管理) · [数据标注](#数据标注) · [训练模型](#训练模型) · [图片识别](#图片识别) · [设置](#设置) · [应用内操作说明](#应用内操作说明)

## 环境部署

![环境部署页，含部署和检测按钮、工作目录、CPU 选项与部署日志](docs/images/setup-zh.png)

1. 确认可写的英文工作目录。新安装默认尝试 `C:\YoloHelper`，项目、模型和训练结果保存在工作目录中。
2. 已安装 YOLO 环境时，点「环境检测」离线检查。点「查找已有环境」可从 Conda 清单选择环境，也可以手动指定 `python.exe`。可在 Miniconda Prompt 运行 `conda env list` 查看清单。
3. 需要新装时，点「一键部署环境」。安装阶段、下载进度和日志显示在本页。安装完成后检查计算设备，勾选「训练和识别使用 CPU」可强制使用 CPU。

「设置 → 常规」可选主题和 24 张图片的示例项目。「环境工具」可导出健康报告、制作及导入独立 Conda 环境。请同时复制 ZIP 和 .sha256 文件，只导入可信来源。

YOLOv8、YOLO11 和 YOLO26 共用环境。旧版 `yolov8` 可继续使用。「环境检测」可离线验证三代 n 规格检测模型在 CPU 和可用 CUDA 设备上的前向与反向计算。权重按需下载。[查看检测说明](USER_GUIDE.md#检测模型兼容性)

Miniconda、conda-forge 和普通 pip 依赖优先使用清华镜像。程序按显卡和驱动选择配套的 PyTorch 和 torchvision，按响应时间排序下载源，支持断点续传。可通过「环境工具」下载或导入 PyTorch 安装包。通过 SHA-256 校验后，在 Conda 的 `yolohelper` 环境中用 pip 安装。部署页会提示 CPU 回退。点「环境工具 → 打开安装包目录」可放入匹配的轮子后重新部署。[RTX 5070 安装包说明](USER_GUIDE.md#rtx-5070-部署)

使用内置部署环境成功完成训练后，软件会清理 `downloads/automatic-installers` 里的自动下载安装包。放在 `downloads/wheels` 里的离线包可继续用于重新部署。

## 项目管理

![项目管理页，显示项目列表、完整路径及标注、训练和文件夹入口](docs/images/projects-zh.png)

点击左侧「项目」查看项目名称和完整路径。可以新建项目，或选中已有项目进入标注、训练，打开 `project.json`、项目目录、图片目录、训练目录或识别目录。新项目保存在工作目录的 `projects` 下，中文名称的项目用拼音作为文件夹名，界面保留中文名称。多音字采用字表默认读音。旧项目沿用原有路径。[项目文件和输出路径](USER_GUIDE.md#项目管理)

选择左栏中的项目，中间列会显示该项目的已训练模型数量和列表。选中模型后，可在右侧查看详情、用于识别、查看训练报告、打开该次训练目录或删除该次训练记录。再次点击当前选中的模型可返回项目详情。

选中项目后可点击「删除项目」。确认名称和目录后，点击「永久删除」会删除整个项目文件夹及其中的文件。

## 数据标注

![数据标注页，中间是航天员图片和 person 标注框，右侧是类别、标注和图片列表](docs/images/annotation-zh.png)

截图中的航天员照片由 NASA 提供。[图片来源](https://flic.kr/p/r9qvLn)

1. 点击「新建项目」默认使用矩形框。「高级设置」中可以选择实例分割、关键点或旋转框。选择图片、文件夹，或把图片拖到画布。
2. 在右侧添加并选中类别，再在画布上标注。修改会自动保存。图片按「待标注」和「已标注」分组，负样本归入「已标注」。切图时画布自动恢复「适应」缩放。图片列表支持 Ctrl+单击增减单张、Shift+单击选中连续范围，并可批量移除和撤回。
3. 点击「自动标注」，选「划线选中目标」，选择类别并点击「加载模型」。模型就绪后点「开始划线」，在目标内部划一小段。松开鼠标后，矩形框项目生成候选框，实例分割项目生成候选轮廓。检查后点击「应用所选」。[自动标注方式](USER_GUIDE.md#自动标注)
4. 点「导出数据集」按 YOLO 格式导出图片、标签和 `data.yaml`，也可以直接在「训练模型」中选用项目。

点击「导入数据集」可把 YoloHelper 以前导出的图片与标注合并进当前项目。核对原目录和目标目录后再确认。导入成功后，整个数据集会移入项目的 `datasets` 目录，原位置的文件夹会消失。[数据集导入步骤](USER_GUIDE.md#导入已标注的数据集)

导入、导出成功后会短暂显示提示，可继续操作。图片数量和目录可在窗口底部查看。

矩形框检测使用同一个工具绘制和编辑。选中类别后，从图片空白处拖动即可画框。单击现有框或右侧标注列表中的对应项可显示控制点，拖框内部可移动，拖控制点可调整大小。按住 `Shift` 可从已有框内开始画新框。实例分割、关键点和旋转框项目仍用 `W` / `V` 切换绘制和调整工具。

<details>
<summary>查看自动标注窗口</summary>

![自动标注窗口，选择划线选中目标并填写类别](docs/images/auto-label-zh.png)

</details>

标注项目打开时，按 `Ctrl+Alt+F` 截取鼠标所在显示器，按 `Ctrl+Alt+S` 拖选区域。截图会加入项目，可在「截图热键」分别修改绑定。[标注快捷键](USER_GUIDE.md#截图和快捷键)

划线、框选和提示词使用 Labelme 7.11.1 采用的 OSAM 0.12.1 引擎。划线和框选共用约 40 MiB 的模型，点「加载模型」可以安装缺少的组件、查看下载进度和日志、校验已有缓存。使用已有 Python 环境时，缺少的组件会安装到工作目录的 `auto-label` 下。图片由本机处理。[OSAM](https://github.com/wkentaro/osam)

## 训练模型

矩形框检测项目可以切换到「云端训练」，点「连接服务器」，核对 SSH 主机指纹后检查环境、上传并训练。Windows 本机无需安装 Python 或 CUDA。可手动找回任务并取回模型。断开或停止训练后仍需在云平台核对计费并按需关机。[云端训练说明](USER_GUIDE.md#ssh-云端训练)

![模型训练页，配置训练项目、模型大小、轮数、图片尺寸和批量大小](docs/images/training-zh.png)

1. 选择已经标注的项目。至少准备两张标有目标的图片供训练和验证使用，训练集需要覆盖所有目标类别。
2. 选择模型大小。首次验证可用 `n`，`s` 适合轻量应用，`m` 适合独显常规训练，`l` 和 `x` 适合显存和训练时间充足时尝试。「训练参数」默认展开，推荐行按可用的已标注图片和负样本数量、模型大小及当前 CPU 或 GPU 给出起步值。按需填写训练轮数、图片尺寸和批量大小，然后点「开始训练」。将鼠标停在参数旁的「?」上可查看含义。
3. 在「训练日志」查看进度。完成后点「查看训练报告」，查看验证指标表与逐轮指标、损失曲线。也可在「图片识别」选中历史模型，再点「查看训练报告」。权重文件保存在项目的 `runs\<训练记录>\trained\weights\best.pt`。[训练报告说明](USER_GUIDE.md#训练报告)
4. 点「导出 ONNX」，选择当前项目最新训练权重或本地 `.pt`，然后保存成固定输入尺寸为 640×640 的 `.onnx` 文件。[导出步骤](USER_GUIDE.md#导出-onnx)

## 图片识别

![图片识别页，使用 YOLOv8n 在 CPU 上识别出一个 person 目标](docs/images/prediction-zh.png)

1. 从「历史模型」选择训练结果，或点「本地模型」选择 .pt 或 Ultralytics ONNX。在「更多识别」中选择视频、文件夹或实时识别。视频和文件夹任务可提前勾选保存完整结果。
   对效果不满意的训练结果，可在历史模型旁点「删除模型」，确认后移除该次训练生成的权重、报告、日志和数据集副本。项目中的原始图片与标注保留。
2. 点「选择图片」，再点「开始识别」。在预览区查看检测框、分割轮廓、关键点或旋转框，具体结果由所选模型决定。
3. 默认仅预览。在「识别结果」中保存当前图片或导出完整结果和报告。
4. 打开「窗口实时识别」，通过鼠标图标在屏幕上点选目标窗口。点「选择识别区域」，在完整预览上拖框，被遮挡的部分也可以框选。若完整预览不可用，可直接预览可见部分。最低置信度可设为 0 到 1。鼠标点击后系统指针立即恢复到原位置。窗口在后台时也能识别可见部分，自动点击和按键仅在前台执行。选区完全不可见时自动暂停。「停止」和「继续」会在同一位置按运行状态切换，停止后可沿用本次设置继续识别。按 `Ctrl+Alt+F12` 也可停止。[窗口实时识别步骤](USER_GUIDE.md#窗口实时识别)
5. 打开「摄像头实时识别」，选择 Windows 中的摄像头和置信度，然后点「开始识别」。识别时可直接切换摄像头。停止后可沿用设置继续。[摄像头实时识别步骤](USER_GUIDE.md#摄像头实时识别)

## 设置

![设置中的更新页，显示下载中心完整网址和复制网址按钮](docs/images/download-center-zh.png)

![设置页，左侧有常规、更新与关于，右侧显示应用语言选项](docs/images/settings-zh.png)

- 点左下角齿轮，再点菜单里的「设置」。在「常规」中选「跟随 Windows」「简体中文」或「English」。选择后自动保存，下次启动生效。
- v1.36.14 起优先通过 [更新站](https://update.huchengrui.me/) 检查并下载，连接或校验失败时尝试 GitHub。启动时自动检查，也可在齿轮菜单或设置页点「检查更新」。弹窗列出本机尚未安装的各版日志，显示来源和进度。安装前验证更新清单签名、文件大小和 SHA-256。程序目录需要可写。
- 从 v1.20.0 起，有适配当前版本的增量包时，应用内更新只下载变化的程序文件。增量包不可用或校验失败时，会自动改用完整 ZIP。
- 「关于」显示当前版本并提供 GitHub 项目链接。
- 运行时可在 Windows 任务栏通知区域找到 YoloHelper 图标，也可以点上箭头查看隐藏图标。左键恢复窗口，右键可打开或退出。再次运行程序会切回已打开的窗口。
- 从齿轮菜单或「设置 → 关于」打开「反馈与建议」，点「在应用内填写问卷」即可填写并提交。事先填写描述时，问卷会预填反馈类型和草稿。环境部署失败时可从错误弹窗进入，并选择是否附带日志。也可在 GitHub 登录后提交公开反馈。[腾讯问卷](https://wj.qq.com/s2/29033510/x1u9/) · [反馈操作步骤](USER_GUIDE.md#反馈与建议)

如果更新提示有其他窗口正在运行，请先关闭多开的旧版窗口，再重试。

v1.36.13 及更早版本无法连接 GitHub 时，请在 [下载中心](https://update.huchengrui.me/) 下载安装包升级一次。使用便携版时，把完整 ZIP 解压到新目录。继续选择原工作目录即可使用已有项目。[手动更新步骤](USER_GUIDE.md#应用内更新连不上)

## 应用内操作说明

![应用内操作说明窗口，显示部署和检查环境、语言和更新等说明](docs/images/guide-zh.png)

点击侧栏底部的问号「说明」，可以查看环境检测、标注、截图、训练和识别的操作步骤及快捷键。

## 构建与运行

在 Windows x64 上使用 .NET 10 SDK。

```powershell
dotnet build .\YOLOStudio.csproj -c Release
dotnet publish .\YOLOStudio.csproj -c Release -r win-x64 --self-contained true -o .\publish\YoloHelper
```

程序在受管 Miniconda 环境中使用 Ultralytics v8.4.230。Ultralytics 的许可证与源码随其压缩包提供。自动标注使用的权重许可证见模型仓库。[Ultralytics v8.4.230](https://github.com/ultralytics/ultralytics/tree/v8.4.230) · [YOLO-World](https://github.com/AILab-CVC/YOLO-World) · [EfficientSAM](https://github.com/yformer/EfficientSAM)

## 开源协议

YoloHelper 自有源码采用 **GNU Affero General Public License v3.0（AGPL-3.0-only）**，包括 Windows 程序、Python Worker、构建与安装脚本。可按协议使用、修改和分发，包括商业使用。分发修改版本时应按协议提供相应源码。若以修改版程序向用户提供网络交互，也须按第 13 条提供相应源码。[许可证正文](LICENSE)

每个新发布的安装包和便携包在 `licenses/` 中提供许可文件和对应版本的源码链接，也可从 GitHub 发布页下载相同标签的源码。随包分发的依赖、按需下载的模型、项目标识和第三方素材各自保留其许可与权利。单独分发权重时，请查看模型来源的条款。[第三方许可声明](THIRD-PARTY-NOTICES.txt) · [正式版本](https://github.com/laoda-zhui/YoloHelper/releases)

## 发布更新

使用 PowerShell 7.4+、.NET 10 SDK、GitHub CLI 和 Inno Setup 6.7.4，并将对应版本的 `ChineseSimplified.isl` 放进 Inno Setup 的 `Languages` 目录。首次配置时运行 `gh auth login` 授权发布。[Inno Setup 简体中文语言文件](https://github.com/jrsoftware/issrc/blob/is-6_7_4/Files/Languages/Unofficial/ChineseSimplified.isl)

```powershell
.\scripts\Publish-Release.ps1
```

更新 `YOLOStudio.csproj` 的版本，并在 `scripts/release-history.json` 为该版本新增 `version`、`notes` 和 `notes_en`，提交后从 `main` 运行。正式发布还需 Windows 用户的发布签名密钥，以及已登录对应免费工作区的 EdgeOne CLI。脚本先发布和校验 GitHub，再同步更新站并回读文件。产物保存在 `%LOCALAPPDATA%\YoloHelperRelease\<版本>`。发布中断时在同一提交重跑即可复用产物、补传缺失附件并核验网站。[签名](docs/plans/PLAN-1.36.14.md) · [发布、测试与恢复](docs/plans/PLAN-1.36.15.md)

加 `-BuildOnly` 可仅生成本地发布文件。工具不在 PATH 时可用 `-Dotnet`、`-GitHubCli` 或 `-InnoSetupCompiler` 指定路径。
