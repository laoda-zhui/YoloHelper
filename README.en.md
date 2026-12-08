# YoloHelper

[简体中文](README.zh-CN.md) · [English](README.en.md)

YoloHelper is a Windows desktop app for setting up YOLOv8, annotating images, exporting datasets, training models, and running image inference. The workspace you select in the app stores your projects, screenshots, training outputs, and cached weights. YoloHelper supports Windows 10 22H2 / LTSC 2021 x64 and Windows 11 x64.

[Download the Windows x64 portable package](https://github.com/laoda-zhui/YoloHelper/releases/latest) · [Read the Chinese user guide](USER_GUIDE.md)

## Getting started

Extract the complete portable package and run `YoloHelper\YoloHelper.exe`. Setup can use an `ultralytics-8.4.230.zip` file placed next to the application folder. Upgrades keep your existing workspace and settings.

Setup uses the Tsinghua mirrors first for Miniconda, conda-forge, and standard pip dependencies. The app selects matching PyTorch and torchvision versions for your GPU and driver, downloads and verifies the wheels, then runs `python -m pip install` inside the Conda `yolov8` environment. If CUDA installation or verification fails, the app tries CPU packages, with the Tsinghua PyPI mirror and PyPI available as additional sources. The setup page shows each stage and a download percentage when the server provides a file size. First-time setup and model weight downloads require internet access.

Use the environment check to verify an existing YOLO installation offline. Choose any registered Conda environment, or select its `python.exe` manually. Once the check passes, you can use that environment for training and inference. Run `conda env list` in Miniconda Prompt to see registered environments.

## Annotation and screenshots

Automatic annotation lets you preview suggestions for the current image, select individual results, and apply them together. Bounding-box detection, instance segmentation, keypoints, and oriented bounding boxes can all use YOLO weights for the matching task. Detection and instance segmentation also support text prompts through the local OSAM 0.12.1 engine used by Labelme 7.11.1. Instance segmentation can generate an outline from a box around the object. OSAM and the CPU build of ONNX Runtime install on first use. OSAM manages its own model cache. [OSAM](https://github.com/wkentaro/osam)

From an open annotation project, press `Ctrl+Alt+F` to capture the display under the pointer or `Ctrl+Alt+S` to select a region. The two shortcuts can be configured separately. Open **Guide** at the lower left for instructions inside the app.

## Language and updates

Select **Settings** at the lower left to open the menu on its right. Under **Language**, choose **Follow Windows**, **简体中文**, or **English**. Your choice is saved immediately and takes effect the next time you start YoloHelper. The default uses Simplified Chinese when the Windows display language is Chinese and English otherwise.

The Settings menu shows the installed version. YoloHelper checks public GitHub Releases at startup. Select **Settings → Check for updates** to check manually. When a release is available, the app shows its version and release notes. Confirm to download, install, and restart. Your account needs write access to the application folder to install an update.

Select **Settings → GitHub project page** to open the repository.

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
.\scripts\New-UpdateManifest.ps1 -Version v1.7.2 -ZipPath .\YoloHelper-1.7.2-win-x64.zip -ReleaseNotesPath .\release-notes.zh-CN.md -EnglishReleaseNotesPath .\release-notes.en.md
```

Upload `YoloHelper-update.json` and the ZIP to the same public GitHub release and mark it as Latest.
