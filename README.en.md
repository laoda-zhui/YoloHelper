# YoloHelper

[简体中文](README.zh-CN.md) · [English](README.en.md)

YoloHelper is a Windows desktop app for setting up YOLOv8, annotating images, exporting datasets, training models, and running image inference. The workspace you select in the app stores your projects, screenshots, training outputs, and cached weights. YoloHelper supports Windows 10 22H2 / LTSC 2021 x64 and Windows 11 x64.

[Download the Windows x64 portable package](https://github.com/laoda-zhui/YoloHelper/releases/latest) · [Read the Chinese user guide](USER_GUIDE.md)

## Getting started

Extract the complete portable package and run `YoloHelper\YoloHelper.exe`. Setup can use an `ultralytics-8.4.230.zip` file placed next to the application folder. Upgrades keep your existing workspace and settings.

Setup uses Tsinghua mirrors first for Miniconda, conda-forge, and standard pip dependencies. The app selects matching PyTorch and torchvision wheels for your GPU and driver and tries the Shanghai Jiao Tong University mirror for CUDA wheels first. After SHA-256 verification, it installs them with pip in the Conda `yolov8` environment. Setup indicates CPU fallback and offers **Open wheel folder** to supply matching wheels before trying again.

Use the environment check to verify an existing YOLO installation offline. Choose any registered Conda environment, or select its `python.exe` manually. Once the check passes, you can use that environment for training and inference. Run `conda env list` in Miniconda Prompt to see registered environments.

## Annotation and screenshots

Automatic annotation lets you preview suggestions for the current image, select individual results, and apply them together. Bounding-box detection, instance segmentation, keypoints, and oriented bounding boxes can all use YOLO weights for the matching task. Detection and instance segmentation also support text prompts through the local OSAM 0.12.1 engine used by Labelme 7.11.1. Instance segmentation can generate an outline from a box around the object. OSAM and the CPU build of ONNX Runtime install on first use. OSAM manages its own model cache. [OSAM](https://github.com/wkentaro/osam)

From an open annotation project, press `Ctrl+Alt+F` to capture the display under the pointer or `Ctrl+Alt+S` to select a region. The two shortcuts can be configured separately. Open **Guide** at the lower left for instructions inside the app.

## Language and updates

Select the gear at the lower left, then choose **Settings**. Under **General**, choose **Follow Windows**, **简体中文**, or **English**. Language changes are saved immediately and applied on the next launch.

YoloHelper checks GitHub Releases at startup. To check manually, choose **Check for updates** in the gear menu or open **Updates** on the settings page. Review the release notes before choosing whether to download and restart. Installing an update requires write access to the application folder.

Open **About** on the settings page for the installed version and the GitHub project link.

## Building from source

Use the .NET 10 SDK on Windows x64.

```powershell
dotnet build .\YOLOStudio.csproj -c Release
dotnet publish .\YOLOStudio.csproj -c Release -r win-x64 --self-contained true -o .\publish\YoloHelper
```

The app uses Ultralytics v8.4.230 in a managed Miniconda environment. The Ultralytics archive includes its source and license. See the model repositories for the automatic annotation weight licenses. [Ultralytics v8.4.230](https://github.com/ultralytics/ultralytics/tree/v8.4.230) · [YOLO-World](https://github.com/AILab-CVC/YOLO-World) · [EfficientSAM](https://github.com/yformer/EfficientSAM)

## Publishing an update

Generate the update manifest from the final portable ZIP and the Chinese and English release notes saved as UTF-8. Use the same version in the project, the release tag, and the ZIP file name.

```powershell
.\scripts\New-UpdateManifest.ps1 -Version v1.8.0 -ZipPath .\YoloHelper-1.8.0-win-x64.zip -ReleaseNotesPath .\release-notes.zh-CN.md -EnglishReleaseNotesPath .\release-notes.en.md
```

Upload `YoloHelper-update.json` and the ZIP to the same public GitHub release and mark it as Latest.
