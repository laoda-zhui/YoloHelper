# YoloHelper

这是一个一站式图形化帮助训练yolo的软件

YoloHelper 支持在 Windows 上标注、导出、训练和识别 YOLOv8 数据。项目、截图、训练结果和权重缓存在应用内选择的工作目录下。

[下载 Windows x64 便携包](https://github.com/laoda-zhui/YoloHelper/releases) · [查看使用说明](USER_GUIDE.md)

## 构建与运行

在 Windows x64 上使用 .NET 10 SDK。

```powershell
dotnet build .\YOLOStudio.csproj -c Release
dotnet publish .\YOLOStudio.csproj -c Release -r win-x64 --self-contained true -o .\publish\YoloHelper
```

解压后运行 `YoloHelper\YoloHelper.exe`。保留完整应用目录。与应用目录并列的 `ultralytics-8.4.230.zip` 可用于部署。Miniconda 安装包、创建环境用的 conda-forge 和普通 pip 包都优先使用清华镜像，可回退各自的官方源。PyTorch CPU/CUDA 专用轮子由 PyTorch 官方提供。首次部署和首次下载权重需联网。

「环境检测」支持离线检查本机已有环境。点「查找已有环境」可从 Conda 清单选择任意名称的候选，检测通过后即可用于训练和识别。也可以手动指定 `python.exe`。在 Miniconda Prompt 中运行 `conda env list` 可以自行查看清单。

在应用左下角打开「操作说明」。在标注页可使用 `Ctrl+Alt+F` 截取鼠标所在显示器，或使用 `Ctrl+Alt+S` 拖选截图区域。两个热键可分别配置。已有安装沿用原工作目录及设置。

程序在受管 Miniconda 环境中使用 [Ultralytics v8.4.230](https://github.com/ultralytics/ultralytics/tree/v8.4.230)。Ultralytics 的许可证与源码随其压缩包提供。支持的运行目标为 Windows 10 22H2 / LTSC 2021 x64 和 Windows 11 x64。

自动标注支持当前图片的候选预览、逐项勾选与批量确认。四种任务可使用同任务的 YOLO 权重。检测与实例分割还使用 Labelme 7.11.1 采用的 [OSAM 0.12.1](https://github.com/wkentaro/osam) 本地引擎进行提示词标注，分割也支持框选轮廓。OSAM 与 CPU 版 ONNX Runtime 首次按需安装，模型缓存由 OSAM 管理。权重许可证见 [YOLO-World](https://github.com/AILab-CVC/YOLO-World) 与 [EfficientSAM](https://github.com/yformer/EfficientSAM)。
