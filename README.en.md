# YoloHelper

[简体中文](README.zh-CN.md) · [English](README.en.md)

YoloHelper is a Windows desktop app for setting up YOLO, annotating images, exporting datasets, training models, exporting ONNX, and running predictions on images, live windows, and cameras. The workspace you select in the app stores your projects, screenshots, training outputs, and cached weights. YoloHelper supports Windows 10 22H2 / LTSC 2021 x64 and Windows 11 x64.

[Download the Windows x64 installer or portable ZIP](https://update.huchengrui.me/) · [GitHub Releases](https://github.com/laoda-zhui/YoloHelper/releases/latest) · [Chinese user guide](USER_GUIDE.md)

Open [update.huchengrui.me](https://update.huchengrui.me/) from **Download center** at the top right of Environment setup or in the gear menu. To share the address, choose **Settings → Updates → Copy link**.

## Getting started

- **Installer**. Run `YoloHelper-…-win-x64-setup.exe`. It installs for the current user under `%LOCALAPPDATA%\Programs\YoloHelper` by default. Administrator rights are unnecessary. Setup adds a Start menu entry and creates a desktop shortcut by default. Open `Uninstall YoloHelper` in the app folder to uninstall. Projects are kept by default. You can opt in to permanently deleting projects, datasets, and trained models in the current workspace. Run the new installer in the existing installation folder to refresh an older uninstaller.
- **Portable ZIP**. Extract the complete ZIP and run `YoloHelper\YoloHelper.exe`. Both editions bundle the Ultralytics source archive. Other dependencies still require a connection or a local cache. Detection supports YOLOv8, YOLO11 and YOLO26. Only the selected weights are downloaded.

[Environment setup](#environment-setup) · [Projects](#projects) · [Annotation](#annotation) · [Model training](#model-training) · [Image prediction](#image-prediction) · [Settings](#settings) · [In-app user guide](#in-app-user-guide)

## Environment setup

![Environment setup with install and check buttons, workspace, CPU option, and setup log](docs/images/setup-en.png)

1. Choose a writable workspace with an ASCII path. A new installation tries `C:\YoloHelper` first. Your projects, models, and training outputs are stored in the workspace.
2. If YOLO is already installed, select **Check environment** to verify it offline. Use **Find existing environment** to choose a registered Conda environment or browse for `python.exe`. Run `conda env list` in Miniconda Prompt to see the list yourself.
3. For a new installation, select **Install environment**. Watch the setup stages, download progress, and log on this page. Once setup finishes, check the detected device. Select **Use CPU for training and prediction** to run on CPU.

General settings include themes and a 24-image sample project. Environment tools can save a health report and transfer a verified standalone Conda environment. Creation downloads conda-pack. Copy both the ZIP and .sha256 to the target PC. Import runs bundled scripts, so use only trusted packages. GPU drivers and external weights are separate.

YOLOv8, YOLO11 and YOLO26 share one environment. Existing `yolov8` installations remain usable. **Check environment** runs offline forward and backward passes for each n detection model on CPU and the selected CUDA device when available. Weights download on demand.

Setup ranks PyTorch sources by response time and resumes partial downloads where supported. Use **Tools** to download or import a pair of PyTorch wheels. Setup uses Tsinghua mirrors first for Miniconda, conda-forge, and standard pip dependencies. The app selects PyTorch and torchvision for your GPU and driver. It verifies their SHA-256 hashes before installing them with pip in the Conda `yolohelper` environment. The setup page reports CPU fallback. Choose **Tools → Open wheel folder** to supply matching wheels before retrying. [RTX 5070 wheel links](USER_GUIDE.md#rtx-5070-部署)

After a successful training run in the managed environment, YoloHelper removes its automatically downloaded installers from `downloads/automatic-installers`. Keep any offline wheels you want to reuse in `downloads/wheels`.

## Projects

![Projects page showing the project list, full paths, and shortcuts to annotation, training, and folders](docs/images/projects-en.png)

Select **Projects** in the sidebar to see project names and full paths. You can create a project, open an existing one for annotation or training, or open `project.json`, the project folder, and its image, training, and prediction folders. New project folders are stored under the workspace's `projects` folder. Chinese project names use Pinyin for the folder name and keep the original name in the app. Characters with multiple pronunciations use the default reading. Existing projects keep their folders. [Project files and output paths in Chinese](USER_GUIDE.md#项目管理)

Select a project in the left column to see its trained model count and list in the middle. Select a model to see its details, use it for prediction, view its training report, open its training folder, or delete its training run. Select the current model again to return to project details.

To remove a project, select it and click **Delete project**. Check its name and path, then click **Delete permanently** to remove the entire project folder and its files.

## Annotation

![Annotation workspace with a person bounding box on the astronaut photo and lists for classes, annotations, and images](docs/images/annotation-en.png)

NASA provided the astronaut photo used in these screenshots. [Photo source](https://flic.kr/p/r9qvLn)

1. Select **New project** to start with bounding boxes. To use instance segmentation, keypoints, or oriented boxes, choose a task under **Advanced settings**. Import images or a folder, or drag images onto the canvas.
2. Add and select a class on the right, then draw on the canvas. Changes save automatically. The image list separates **Unlabeled** and **Labeled**, and negative samples appear under **Labeled**. Each new image starts fitted to the canvas. Ctrl+click toggles individual images and Shift+click selects a range. Use **Remove selected** and **Undo removal** to manage selected images.
3. Select **Auto-label**, choose **Mark an object with a stroke**, and pick a class. Select **Load model**. Once ready, select **Start marking objects**, then drag a short line inside the object and release. Detection projects get a suggested bounding box, and instance segmentation projects get a suggested outline. Review the result and choose **Apply selected**.
4. Use **Export dataset** to export images, labels, and `data.yaml` in YOLO format, or choose the project directly on the training page.

Use **Import dataset** to merge the images and labels of a previous YoloHelper export into the current project. Review both paths before confirming. On success, the entire dataset folder moves into the project's `datasets` directory. [Dataset import instructions in Chinese](USER_GUIDE.md#导入已标注的数据集)

A brief, non-blocking notification confirms a successful import or export and dismisses itself. See image counts and paths at the bottom of the window.

Bounding box detection uses one tool for drawing and editing. Select a class and drag from an unmarked area of the image to draw a box. Click an existing box or its entry in the annotation list to show its handles. Drag inside the box to move it, or drag a handle to resize it. Hold `Shift` to start a new box inside an existing one. In instance segmentation, keypoint, and oriented box projects, press `W` / `V` to switch between drawing and editing.

<details>
<summary>Show the Auto-label dialog</summary>

![Auto-label dialog with the stroke method and object class selected](docs/images/auto-label-en.png)

</details>

With an annotation project open, press `Ctrl+Alt+F` to capture the monitor under the pointer or `Ctrl+Alt+S` to select a region. Both add images to the project. Change either shortcut under **Hotkeys**.

Stroke, box, and text prompts use the OSAM 0.12.1 engine used by Labelme 7.11.1. Stroke and box prompts share a model of about 40 MiB. Select **Load model** to install missing components, see download progress and logs, and verify any cached files. When using an existing Python environment, missing components are installed under `auto-label` in the workspace. Images are processed locally. [OSAM](https://github.com/wkentaro/osam)

## Model training

For detection projects, choose **Cloud training** and **Connect to server**. Verify the SSH host fingerprint, check the environment and submit a job. You can recover jobs manually and download trained models without Python or CUDA on your PC. Disconnecting or stopping training leaves the server running. Check billing and shut it down through your provider when done.

![Model training with project, model size, epoch, image size, and batch size controls](docs/images/training-en.png)

1. Choose a labeled project. Include at least two images with labeled objects for training and validation. The training split needs examples of every class.
2. Choose a model size. Try `n` for a first run, `s` for lightweight use, `m` for general GPU training, or `l` and `x` when GPU memory and training time are available. **Training parameters** opens expanded. The recommendation row suggests starting values based on eligible labeled and negative images, model size, and whether training uses CPU or GPU. Hover over **?** for each parameter's meaning. Enter your own epochs, image size, and batch size, then select **Start training**.
3. Follow the **Training log**. After training, select **View training report** to see validation metrics, learning curves, and loss curves. On the **Image prediction** page, select a model from history to open its report. Each run saves its weights under `trained\weights\best.pt` in the project's `runs` folder.
4. Select **Export ONNX**, pick the latest weights for the current project or a local `.pt` file, and save an `.onnx` model with a fixed 640 × 640 input. [Export instructions in Chinese](USER_GUIDE.md#导出-onnx)

## Image prediction

![Image prediction showing one person detected by YOLOv8n on CPU](docs/images/prediction-en.png)

1. Select a trained model from **Model history** or choose **Browse model** to load .pt or Ultralytics ONNX weights. Use **More modes** for image folders, videos and live feeds. Results are previewed by default. Enable saving before a video or folder run to export all files in one pass.
   To remove an unsuccessful training run, select **Delete model** beside the history list and confirm. This removes the run's weights, report, log, and dataset copy while keeping the project's source images and annotations.
2. Select **Choose image**, then **Run prediction**. The preview shows the model's boxes, segmentation outlines, keypoints, or oriented boxes.
3. Use **Results** to save the current image or export results with reports. Unsaved previews are temporary.
4. Open **Live window prediction** and use the mouse icon to pick a target on the screen. Choose **Select region**, then draw a box on the full preview, including covered areas. If unavailable, choose **Preview visible area**. Set the confidence threshold from 0 to 1. After a simulated mouse click, the system pointer immediately returns to its original position. Prediction uses the visible part of the selected window, even in the background. Actions require the foreground. It pauses when the selected area is fully hidden. The Stop and Resume button switches in place based on the current state, so you can continue with the same settings after stopping. Press `Ctrl+Alt+F12` to stop. [Live window instructions in Chinese](USER_GUIDE.md#窗口实时识别)
5. Open **Live camera prediction**, choose a Windows camera and confidence threshold, then select **Start prediction**. You can switch cameras during prediction and resume with the same settings after stopping. [Live camera instructions in Chinese](USER_GUIDE.md#摄像头实时识别)

## Settings

![Settings and Updates showing the download center address and Copy link button](docs/images/download-center-en.png)

![Settings with General, Updates, and About on the left and the app language control on the right](docs/images/settings-en.png)

- Select the gear at the lower left, then choose **Settings**. Under **General**, choose **Follow Windows**, **简体中文**, or **English**. Your choice saves immediately and takes effect on the next launch.
- Starting with v1.36.14, YoloHelper checks the [update site](https://update.huchengrui.me/) on startup and uses GitHub as a fallback. Choose **Check for updates** from the gear menu or Settings for a manual check. The dialog shows release notes since your installed version, source and progress. The updater verifies the release signature, download size and SHA-256. Installing requires write access to the app folder.
- Since v1.20.0, in-app updates download only changed application files when a patch is available for the installed version. If the patch is unavailable or fails verification, the updater downloads the full ZIP.
- **About** shows the installed version and GitHub project link.
- While YoloHelper is running, look for its icon in the Windows notification area or under the arrow for hidden icons. Left-click to restore the window, or right-click to open or exit YoloHelper. Launching the app again brings the existing window forward.
- Open **Feedback & suggestions** from the gear menu or **Settings → About**, then select **Fill in app** to complete and submit the Tencent form. If you enter a description first, the form prefills the feedback type and draft. You can also open feedback from the environment setup error dialog and choose whether to include the setup log. To post publicly, use **Open GitHub** and sign in. [Tencent form](https://wj.qq.com/s2/29033510/x1u9/) · [YoloHelper Issues](https://github.com/laoda-zhui/YoloHelper/issues)

If an update reports that another YoloHelper window is running, close the extra windows from older versions and retry.

### Updating when the app cannot connect

If v1.36.13 or earlier cannot reach GitHub, use the [download site](https://update.huchengrui.me/) to upgrade once. Close the old app. Run the installer, or extract the portable ZIP into a new folder and open `YoloHelper.exe` from there. Keep using your existing workspace. [GitHub Releases](https://github.com/laoda-zhui/YoloHelper/releases/latest)

## In-app user guide

![In-app user guide with environment setup and language and update instructions](docs/images/guide-en.png)

Select the question mark labeled **Guide** at the bottom of the sidebar for setup, annotation, screenshot, training, and prediction instructions and shortcuts.

## Building from source

Use the .NET 10 SDK on Windows x64.

```powershell
dotnet build .\YOLOStudio.csproj -c Release
dotnet publish .\YOLOStudio.csproj -c Release -r win-x64 --self-contained true -o .\publish\YoloHelper
```

The app uses Ultralytics v8.4.230 in a managed Miniconda environment. The Ultralytics archive includes its source and license. See the model repositories for the automatic annotation weight licenses. [Ultralytics v8.4.230](https://github.com/ultralytics/ultralytics/tree/v8.4.230) · [YOLO-World](https://github.com/AILab-CVC/YOLO-World) · [EfficientSAM](https://github.com/yformer/EfficientSAM)

## Open-source license

YoloHelper source is licensed under **GNU Affero General Public License v3.0 (AGPL-3.0-only)**. This includes the Windows application, Python workers, and build and installer scripts. The license permits use, modification, and redistribution, including commercial use. Provide corresponding source as required when distributing modified versions or when users interact with a modified version over a network under section 13. [License](LICENSE)

New installers and portable packages include license files and a matching source link under `licenses/`. The GitHub release page also links to that version's tagged source. Dependencies, downloaded weights, project branding, and third-party media retain their own licenses and rights. Consult the model's license when redistributing weights. [Third-party notices](THIRD-PARTY-NOTICES.txt) · [Releases](https://github.com/laoda-zhui/YoloHelper/releases)

## Publishing an update

Use PowerShell 7.4 or later, the .NET 10 SDK, GitHub CLI, and Inno Setup 6.7.4. Place the matching `ChineseSimplified.isl` in Inno Setup's `Languages` directory. Run `gh auth login` once to authorize releases. [Inno Setup Simplified Chinese translation](https://github.com/jrsoftware/issrc/blob/is-6_7_4/Files/Languages/Unofficial/ChineseSimplified.isl)

```powershell
.\scripts\Publish-Release.ps1
```

Update the version in `YOLOStudio.csproj` and add its `version`, `notes`, and `notes_en` entry to `scripts/release-history.json`. Commit the changes and publish from `main`. Official publication also needs the Windows user's release signing key and an EdgeOne CLI login to the project's free workspace. The script signs the release, publishes and verifies GitHub assets, then deploys and verifies the update site. Files are saved under `%LOCALAPPDATA%\YoloHelperRelease\<version>`. Rerun from the same commit to retry missing uploads and verify the site. [Signing](docs/plans/PLAN-1.36.14.md) · [Publishing, testing and recovery](docs/plans/PLAN-1.36.15.md)

Add `-BuildOnly` to prepare local release files. Use `-Dotnet`, `-GitHubCli`, or `-InnoSetupCompiler` to pass executable paths if needed.
