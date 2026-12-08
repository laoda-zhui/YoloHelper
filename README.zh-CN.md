# YoloHelper

[简体中文](README.zh-CN.md) · [English](README.en.md)

YoloHelper 是一个 Windows 图形化工具，支持部署 YOLOv8 环境、标注图片、导出数据集、训练模型和运行图片识别。项目、截图、训练结果和权重缓存在应用内选择的工作目录下。支持 Windows 10 22H2 / LTSC 2021 x64 和 Windows 11 x64。

[下载 Windows x64 便携包](https://github.com/laoda-zhui/YoloHelper/releases/latest) · [查看使用说明](USER_GUIDE.md)

## 快速开始

完整解压便携包后运行 `YoloHelper\YoloHelper.exe`。与应用目录并列的 `ultralytics-8.4.230.zip` 可用于部署。已有安装沿用原工作目录及设置。

Miniconda、conda-forge 和普通 pip 依赖优先使用清华镜像。程序按显卡和驱动选择配套的 PyTorch 和 torchvision，CUDA 安装包优先从上海交通大学镜像下载。通过 SHA-256 校验后，在 Conda 的 `yolov8` 环境中用 pip 安装。部署页会提示 CPU 回退，也可以打开安装包目录，将匹配的安装包放入后重新部署。[RTX 5070 安装包说明](USER_GUIDE.md#rtx-5070-部署)

「环境检测」支持离线检查本机已有环境。点「查找已有环境」可从 Conda 清单选择任意名称的候选，检测通过后即可用于训练和识别。也可以手动指定 `python.exe`。在 Miniconda Prompt 中运行 `conda env list` 可以自行查看清单。

## 标注与截图

自动标注支持当前图片的候选预览、逐项勾选与批量确认。矩形框检测、实例分割、关键点和旋转框都可使用同任务的 YOLO 权重。检测和实例分割还支持用 Labelme 7.11.1 采用的 OSAM 0.12.1 本地引擎进行提示词标注。实例分割也能从框选区域生成轮廓。OSAM 与 CPU 版 ONNX Runtime 首次按需安装，模型由 OSAM 缓存。[OSAM](https://github.com/wkentaro/osam)

在标注页可使用 `Ctrl+Alt+F` 截取鼠标所在显示器，或使用 `Ctrl+Alt+S` 拖选截图区域。两个热键可分别配置。点击应用左下角「说明」可查看操作指南。

## 界面语言和更新

点击左下角齿轮，再点菜单里的「设置」。在「常规」中可选择「跟随 Windows」「简体中文」或「English」。选择后自动保存，下次启动生效。

YoloHelper 启动时会检查公开的 GitHub Releases。齿轮菜单的「检查更新」和设置页的「更新」也可手动检查。发现新版后会显示版本号和更新日志，确认后才下载安装并重启。安装需要当前账户有权写入程序文件夹。

在设置页的「关于」可以查看当前版本并打开 GitHub 项目主页。

## 构建与运行

在 Windows x64 上使用 .NET 10 SDK。

```powershell
dotnet build .\YOLOStudio.csproj -c Release
dotnet publish .\YOLOStudio.csproj -c Release -r win-x64 --self-contained true -o .\publish\YoloHelper
```

程序在受管 Miniconda 环境中使用 Ultralytics v8.4.230。Ultralytics 的许可证与源码随其压缩包提供。自动标注使用的权重许可证见模型仓库。[Ultralytics v8.4.230](https://github.com/ultralytics/ultralytics/tree/v8.4.230) · [YOLO-World](https://github.com/AILab-CVC/YOLO-World) · [EfficientSAM](https://github.com/yformer/EfficientSAM)

## 发布更新

完成便携 ZIP 后，用实际发布的 ZIP 和 UTF-8 编码的中英文发布说明生成更新清单。版本号需与项目版本、Release 标签及 ZIP 文件名一致。

```powershell
.\scripts\New-UpdateManifest.ps1 -Version v1.8.0 -ZipPath .\YoloHelper-1.8.0-win-x64.zip -ReleaseNotesPath .\release-notes.zh-CN.md -EnglishReleaseNotesPath .\release-notes.en.md
```

将生成的 `YoloHelper-update.json` 和 ZIP 上传至同一个公开的 GitHub Release，并设为 Latest。
