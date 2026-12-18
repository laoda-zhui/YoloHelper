using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace YoloStudio.Services;

public sealed record EnvironmentStatus(string Root, string CondaExecutable, string Prefix, string Device, string Description)
{
    public string PythonExecutable { get; init; } = Path.Combine(Prefix, "python.exe");
    public bool IsManaged { get; init; } = true;
    public bool CudaFallback { get; init; }
    internal string? DriverAdvice { get; init; }
    internal ModelChecks? Checks { get; init; }
}

public sealed record DeploymentProgress(string Stage, int Percent, int? DownloadPercent = null);

public sealed partial class EnvironmentService
{
    internal const string UltralyticsVersion = "8.4.230";
    private const string ArchiveName = $"ultralytics-{UltralyticsVersion}.zip";
    private const string ArchiveHash = "f3e3f9edb3d69ab580fd2b0aef3bc128e0cb5a26acfba6af3d26cae864abe969";
    private const string OfficialArchive = $"https://github.com/ultralytics/ultralytics/archive/refs/tags/v{UltralyticsVersion}.zip";
    private const string OfficialArchiveDownload = $"https://codeload.github.com/ultralytics/ultralytics/zip/refs/tags/v{UltralyticsVersion}";
    private const string InstallerName = "Miniconda3-py311_26.9.4-1-Windows-x86_64.exe";
    private const string InstallerHash = "a51545474b9d04e0f2a6fcc519cddc9fbfec406e08d3ffeb6242a0de006e1543";
    private const string CondaChannel = "https://conda.anaconda.org/conda-forge";
    private const string TsinghuaCondaChannel = "https://mirrors.tuna.tsinghua.edu.cn/anaconda/cloud/conda-forge";
    private const string TsinghuaPyPi = "https://pypi.tuna.tsinghua.edu.cn/simple";
    private const string PyPi = "https://pypi.org/simple";
    private const string OsamVersion = "0.12.1";
    private const string OnnxRuntimeVersion = "1.23.2";

    private static readonly HttpClient Downloader = new();
    private static readonly Wheel CpuWheel = new("cpu", "2.11.0", "0.26.0", "", new Version(0, 0), 0,
        "51a221769d4a316f4b47a786c12e67c3f4807db8ed13c7b8817ebe73786acbbc", "f0c80af8e2807d52f3d480d9828d550f097ad55589f28aab4d65471b3d636359");
    // PyPI's Windows wheels have unsuffixed filenames and the same +cpu runtime versions.
    private static readonly Wheel PyPiCpuWheel = new("cpu", "2.11.0", "0.26.0", "", new Version(0, 0), 0,
        "73e24aaf8f36ab90d95cd1761208b2eb70841c2a9ca1a3f9061b39fc5331b708", "de6424b12887ad884f39a0ee446994ae3cd3b6a00a9cafe1bead85a031132af0",
        "/packages/d1/bd/9912d30b68845256aabbb4a40aeefeef3c3b20db5211ccda653544ada4b6",
        "/packages/10/58/ed8f7754299f3e91d6414b6dc09f62b3fa7c6e5d63dfe48d69ab81498a37");
    private static readonly Wheel Cuda128 = new("cu128", "2.11.0", "0.26.0", "12.8", new Version(570, 65), 7,
        "90ef0c2454e5296a9fb021ddd42252e4ce1abe2c0a4988a173ef90a6cded0bf5", "d26091b15cd6e3c74c148d9b68c9a901ad6fb9b0f66fa3ea3ab09f04132a07d3");
    private static readonly Wheel Cuda126 = new("cu126", "2.11.0", "0.26.0", "12.6", new Version(560, 76), 5,
        "ce9aeead7950ae8eb48891568f9314a9a4130996b55e797c75e0c0d2846714ae", "67eb5dab7ae058e4a7ce44c682db8dbf28a9b381a658c7f778f08029d37574d4");
    private static readonly Wheel Cuda118 = new("cu118", "2.7.1", "0.22.1", "11.8", new Version(522, 6), 5,
        "584e5ee99d29286b93be2fba3b3f1f5b9d7a4b9055a288eb31b33100a1f09ed9", "98a626661670cd96faeef05b33a140a09f9f134b0ab38d127b6ebbcf73d42bf5");
    private static readonly Wheel[] CpuWheels = [CpuWheel, PyPiCpuWheel];
    private static readonly Wheel[] SupportedWheels = [Cuda128, Cuda126, Cuda118, .. CpuWheels];

    internal const string ProbeScript = """
        import json, os, sys

        chinese = os.environ.get('YOLOHELPER_LANGUAGE', 'zh') == 'zh'

        def translate(zh, en):
            return zh if chinese else en

        # Keep dependency imports offline even when an older package ignores YOLO_OFFLINE.
        def offline(event, args):
            if event in ('socket.connect', 'socket.getaddrinfo', 'socket.gethostbyname',
                         'socket.gethostbyname_ex', 'socket.sendto', 'socket.sendmsg'):
                raise OSError(translate('环境检测期间禁止访问网络。', 'Network access is disabled during the environment check.'))

        sys.addaudithook(offline)
        import site
        site.main()
        mode = sys.argv[1]
        if mode != 'torch':
            versions = dict(Python=sys.version.split()[0], Torch='', Vision='', Ultralytics='')
            if sys.version_info[:2] >= (3, 8):
                from importlib.metadata import PackageNotFoundError, version
                for key, package in [('Torch', 'torch'), ('Vision', 'torchvision'), ('Ultralytics', 'ultralytics')]:
                    try:
                        versions[key] = version(package)
                    except PackageNotFoundError:
                        pass
            print("YOLOHELPER_VERSIONS=" + json.dumps(versions))
        if mode == 'external':
            if sys.version_info[:2] < (3, 10):
                python_version = sys.version.split()[0]
                sys.exit(translate(f'Python {python_version} 版本过低，需要 Python 3.10 或以上。',
                                   f'Python {python_version} is too old. Python 3.10 or later is required.'))
            try:
                torch_version = version('torch')
                version('torchvision')
                yolo_version = version('ultralytics')
            except PackageNotFoundError as error:
                sys.exit(translate(f'已有环境缺少依赖：{error.args[0]}。',
                                   f'The existing environment is missing the dependency {error.args[0]}.'))
            from packaging.version import Version
            if Version(torch_version) < Version('2.6'):
                sys.exit(translate(f'PyTorch {torch_version} 版本过低，需要 PyTorch 2.6 或以上。',
                                   f'PyTorch {torch_version} is too old. PyTorch 2.6 or later is required.'))
            if Version(yolo_version) < Version(sys.argv[2]):
                sys.exit(translate(f'Ultralytics {yolo_version} 缺少兼容的安全加载接口，需要 {sys.argv[2]} 或以上。',
                                   f'Ultralytics {yolo_version} lacks compatible safe loading support. Version {sys.argv[2]} or later is required.'))

        import torch, torchvision

        def exercise(device):
            frame = torch.zeros((1, 1, 4, 4), device=device)
            kernel = torch.ones((1, 1, 2, 2), device=device)
            torch.nn.functional.conv2d(frame, kernel)
            boxes = torch.tensor([[0., 0., 1., 1.]], device=device)
            scores = torch.tensor([0.9], device=device)
            if torchvision.ops.nms(boxes, scores, 0.5).item() != 0:
                raise RuntimeError(translate(f'NMS 在 {device} 上验证失败。', f'NMS verification failed on {device}.'))

        exercise("cpu")
        data = {
            "Python": ".".join(map(str, sys.version_info[:2])),
            "Torch": str(torch.__version__), "Vision": torchvision.__version__,
            "Cuda": torch.version.cuda or "", "Device": "cpu", "Name": "CPU", "Ultralytics": "",
        }
        if torch.version.cuda and torch.cuda.is_available():
            try:
                devices = sorted(range(torch.cuda.device_count()),
                                 key=lambda i: torch.cuda.get_device_properties(i).total_memory,
                                 reverse=True)
            except Exception as error:
                print(translate(f'CUDA 设备查询失败：{error}', f'Could not query CUDA devices: {error}'))
                devices = range(torch.cuda.device_count())
            for i in devices:
                try:
                    exercise(f"cuda:{i}")
                    torch.cuda.synchronize(i)
                    data.update(Device=str(i), Name=torch.cuda.get_device_name(i))
                    break
                except Exception as error:
                    print(translate(f'CUDA {i} 验证失败：{error}', f'CUDA device {i} failed verification: {error}'))

        if mode != "torch":
            import ultralytics
            data["Ultralytics"] = ultralytics.__version__
        if mode == 'external':
            import cv2
            from PIL import Image
            from ultralytics import YOLO, settings
            from ultralytics.nn import tasks
            from ultralytics.utils import SAFE_LOAD, ops

            if not (SAFE_LOAD and getattr(getattr(tasks, '_SafeLoad', None), 'SUPPORTED', False)
                    and hasattr(torch.serialization, 'get_unsafe_globals_in_checkpoint')):
                sys.exit(translate('Ultralytics 与 PyTorch 的受限权重加载检查未通过。',
                                   'Ultralytics and PyTorch did not pass the restricted weight-loading check.'))
        if mode != 'torch':
            import gc
            torch.set_num_threads(min(4, torch.get_num_threads()))
            torch.manual_seed(42)

            def test_family(family, device):
                from ultralytics.cfg import get_cfg
                from ultralytics.nn.tasks import DetectionModel
                net = DetectionModel(family.lower() + 'n.yaml', nc=1, verbose=False).to(device).train()
                net.args = get_cfg()
                batch = dict(img=torch.rand(2, 3, 96, 96, device=device),
                             batch_idx=torch.arange(2, device=device),
                             cls=torch.zeros(2, 1, device=device),
                             bboxes=torch.tensor([[.5, .5, .3, .3], [.4, .4, .25, .25]], device=device))
                loss = net(batch)[0].sum()
                loss.backward()
                grad = next(net.parameters()).grad
                if grad is None or not torch.isfinite(loss) or not torch.isfinite(grad).all():
                    raise RuntimeError(translate('损失或梯度异常', 'Invalid loss or gradient'))

            def check_models(device):
                results = {}
                for family in sys.argv[3:]:
                    try:
                        test_family(family, device)
                        results[family] = ''
                    except Exception as error:
                        results[family] = f'{type(error).__name__}: {error}'[:500]
                    gc.collect()
                return results

            print(translate('正在离线验证检测模型的前向和反向计算…', 'Checking detection models offline with forward and backward passes…'))
            cpu = check_models('cpu')
            gpu = check_models('cuda:' + data['Device']) if data['Device'] != 'cpu' else None
            data['Checks'] = dict(Cpu=cpu, Gpu=gpu)
        print("YOLOSTUDIO_PROBE=" + json.dumps(data))
        """;

    private readonly string _root;
    private readonly string _prefix;
    private readonly string _downloads;
    private readonly string _automaticInstallers;
    private readonly string _managedConda;

    public EnvironmentService(string root)
    {
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException(T(
                "请选择本地磁盘上的完整英文目录。",
                "Choose a full path on a local disk using only English letters and supported ASCII characters."), nameof(root));

        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string drive = Path.GetPathRoot(_root) ?? string.Empty;
        if (drive.Length != 3 || drive[1] != ':' || _root.Length == drive.Length ||
            _root[drive.Length..].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('\\' or ' ' or '.' or '_' or '-')))
        {
            throw new ArgumentException(T(
                "环境目录请使用本地磁盘下的英文文件夹，例如 C:\\YoloHelper。",
                "Use an English folder path on a local drive, such as C:\\YoloHelper."), nameof(root));
        }

        var paths = WorkspacePrefixes(_root).ToArray();
        // Keep managed environments in place, including pre-1.35.1 installations.
        _prefix = paths.FirstOrDefault(path => File.Exists(OwnerMarker(path)))
            ?? (Path.Exists(paths[0]) ? paths[1] : paths[0]);
        _downloads = Path.Combine(_root, "downloads");
        _automaticInstallers = Path.Combine(_downloads, "automatic-installers");
        _managedConda = Path.Combine(_root, "miniconda3");
    }

    private async Task<EnvironmentStatus?> VerifyManagedAsync(Action<string> log, CancellationToken ct)
    {
        if (!File.Exists(OwnerMarker(_prefix))) return null;
        string conda = FindCondaExecutables().FirstOrDefault() ?? string.Empty;
        var ready = await GetReadyStatusAsync(conda, log, ct);
        if (ready is null) Issue ??= FailedCheck(Path.Combine(_prefix, "python.exe"), true);
        return ready;
    }

    public async Task<EnvironmentStatus> DeployAsync(Action<string> log, CancellationToken ct,
        IProgress<DeploymentProgress>? progress = null)
    {
        void Report(int percent, string stage, int? downloadPercent = null) =>
            progress?.Report(new DeploymentProgress(stage, percent, downloadPercent));

        Report(5, T("正在检测显卡和已有环境", "Checking the GPU and existing environment"));
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_downloads);
        using FileStream deploymentLock = File.Open(Path.Combine(_root, "deployment.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);

        Wheel[] candidates = await GetWheelCandidatesAsync(log, ct);
        bool hasCudaCandidate = candidates.Any(wheel => wheel.Cuda.Length > 0);
        EnvironmentStatus? existing = await VerifyManagedAsync(log, ct);
        bool repairModels = existing?.Checks?.Failed("cpu") == true;
        if (existing is not null && !repairModels && (existing.Device != "cpu" || !hasCudaCandidate))
        {
            log(T($"现有环境已验证 · {existing.Description}", $"Existing environment verified · {existing.Description}"));
            Report(100, T("现有环境已验证", "Existing environment verified"));
            return existing with { DriverAdvice = DriverAdvice };
        }

        // A working Python and matching operators only need the Ultralytics package.
        if ((existing is null || repairModels) && File.Exists(OwnerMarker(_prefix)) && File.Exists(Path.Combine(_prefix, "python.exe")))
        {
            var current = new EnvironmentStatus(_root, FindCondaExecutables().FirstOrDefault() ?? "", _prefix, "cpu", "");
            var stack = await ProbeAsync(current, false, log, ct);
            if (stack?.Python == "3.11" && SupportedWheels.Any(w => Accepts(w, stack)) &&
                (stack.Device != "cpu" || !hasCudaCandidate) &&
                await RunAsync(CreatePythonStartInfo(current, ["-m", "pip", "--version"]), log, ct) == 0)
            {
                log(T("保留已验证的 Python、PyTorch 和 torchvision，仅更新 Ultralytics 及所需依赖。",
                    "Keeping verified Python, PyTorch and torchvision. Updating Ultralytics and required dependencies."));
                var source = await GetUltralyticsArchiveAsync(log, ct, value =>
                    Report(40, T("正在下载 Ultralytics 源码包", "Downloading the Ultralytics source archive"), value));
                return await FinishAsync(current, source);
            }
        }

        ClaimDirectory(_prefix);
        Report(15, T("正在准备 Miniconda", "Preparing Miniconda"));
        string conda = await FindOrInstallCondaAsync(log, ct, (stage, value) => Report(15, stage, value));
        Report(30, T($"正在准备 {Path.GetFileName(_prefix)} · Python 3.11", $"Preparing {Path.GetFileName(_prefix)} · Python 3.11"));
        await EnsurePythonAsync(conda, log, ct);

        Report(40, T("正在检查 Ultralytics 源码包", "Checking the Ultralytics source archive"));
        string archive = await GetUltralyticsArchiveAsync(log, ct, value =>
            Report(40, T("正在下载 Ultralytics 源码包", "Downloading the Ultralytics source archive"), value));
        var installing = new EnvironmentStatus(_root, conda, _prefix, "cpu", string.Empty);
        Report(50, T("正在检查 PyTorch", "Checking PyTorch"));
        ProbeResult? probe = await ProbeAsync(installing, false, log, ct);
        // Avoid replacing a working CUDA stack for an Ultralytics-only update.
        var working = candidates.FirstOrDefault(w => w.Cuda.Length > 0 && Accepts(w, probe));
        if (working is not null) candidates = [working];
        Wheel? selected = null;
        // Prefer a complete verified local CPU pair before making any CPU network requests.
        if (candidates.Contains(PyPiCpuWheel) && await HasOfflinePairAsync(PyPiCpuWheel, ct))
            candidates = [.. candidates.Where(w => w.Cuda.Length != 0), PyPiCpuWheel, CpuWheel];
        bool triedCuda = false;
        foreach (Wheel candidate in candidates)
        {
            if (candidate.Cuda.Length > 0)
                triedCuda = true;
            else if (triedCuda)
            {
                log(T("CUDA 安装或验证未完成，正在改用 CPU 版 PyTorch。",
                    "CUDA installation or validation failed. Trying CPU PyTorch."));
                triedCuda = false;
            }

            if (Accepts(candidate, probe))
            {
                selected = candidate;
                break;
            }

            if (candidate == PyPiCpuWheel)
                log(T("使用 PyPI 的 Windows CPU 安装包，版本保持不变。",
                    "Using the same CPU version from PyPI for Windows."));
            log(T(
                $"正在安装官方 PyTorch {candidate.Torch} · {candidate.DisplayName}",
                $"Installing official PyTorch {candidate.Torch} · {candidate.DisplayName}"));
            bool installed = await InstallTorchAsync(installing, candidate, log, (stage, value) => Report(50, stage, value), ct, candidate == candidates[^1]);
            if (installed || probe is not null)
            {
                Report(50, T($"正在验证 PyTorch · {candidate.DisplayName}", $"Verifying PyTorch · {candidate.DisplayName}"));
                probe = await ProbeAsync(installing, false, log, ct);
                if (installed && Accepts(candidate, probe))
                {
                    selected = candidate;
                    break;
                }
            }

            if (candidate != candidates[^1] && candidate.Cuda.Length == 0 && !installed) continue;
            log(installed
                ? T($"{candidate.DisplayName} 算子验证未通过。", $"{candidate.DisplayName} failed operator validation.")
                : T($"{candidate.DisplayName} 安装未完成，请查看前面的下载或 pip 错误。", $"{candidate.DisplayName} installation did not complete. See the download or pip error above."));
        }

        if (selected is null)
            throw new InvalidOperationException(T(
                "PyTorch 安装失败。请检查上方日志。如果网络受限，可将配套的 torch 和 torchvision 放入「环境工具 → 打开安装包目录」后重试。",
                "PyTorch installation failed. Check the log. For network errors, use Tools → Open wheel folder, add matching torch and torchvision wheels and retry."));

        return await FinishAsync(installing, archive);

        async Task<EnvironmentStatus> FinishAsync(EnvironmentStatus installing, string archive)
        {
            string installingUltralytics = T($"正在安装 Ultralytics {UltralyticsVersion}", $"Installing Ultralytics {UltralyticsVersion}");
            Report(82, installingUltralytics);
            log(installingUltralytics);
            // Installing the local source archive replaces the framework while keeping satisfied dependencies.
            if (await InstallPipAsync(installing, [archive], log, ct) != 0)
                throw new InvalidOperationException(T(
                    "Ultralytics 或其依赖安装失败。请检查日志后重试。",
                    "Ultralytics or a dependency failed to install. Check the log and try again."));

            Report(95, T("正在离线验证环境和检测模型", "Checking the environment and detection models offline"));
            EnvironmentStatus? ready = await GetReadyStatusAsync(installing.CondaExecutable, log, ct);
            if (ready is null)
                throw new InvalidOperationException(T(
                    "环境安装完成，但 Python、PyTorch 或 Ultralytics 验证失败。请检查日志后重试。",
                    "Installation finished, but Python, PyTorch, or Ultralytics failed verification. Check the log and try again."));

            if (hasCudaCandidate && ready.Device == "cpu")
            {
                ready = ready with { CudaFallback = true };
                log(T("已部署 CPU 环境。修复 CUDA 下载或准备匹配的安装包后，可在原工作目录重新部署以启用显卡。",
                    "A CPU environment is ready. To enable the GPU, resolve the CUDA download error or supply the matching wheels, then redeploy using the same workspace."));
            }
            if (ready.Device == "cpu") ready = ready with { DriverAdvice = DriverAdvice };
            var summary = ready.Checks?.Failed(ready.Device) == true
                ? T("已安装，部分模型未通过检测", "Installed with model check failures")
                : T("部署完成", "Deployment complete");
            log($"{summary} · {ready.Description}");
            Report(100, summary);
            return ready;
        }
    }

    public async Task<string?> PrepareAutoAnnotationAsync(EnvironmentStatus status, Action<string> log, CancellationToken ct)
    {
        if (status.IsManaged && (!string.Equals(status.Prefix, _prefix, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(OwnerMarker(_prefix)) || !File.Exists(Path.Combine(_prefix, "python.exe"))))
        {
            throw new InvalidOperationException(T(
                "请先部署 YoloHelper 环境，再使用自动标注。",
                "Deploy the YoloHelper environment before using auto-labeling."));
        }

        FileStream preparationLock;
        try
        {
            preparationLock = File.Open(Path.Combine(_root, "deployment.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new InvalidOperationException(T(
                "暂时无法锁定环境。请等待其它环境操作完成后重试。",
                "The environment is locked. Wait for other environment operations to finish and try again."), error);
        }
        using var heldLock = preparationLock;

        string? packagesDirectory = null;
        if (!status.IsManaged)
        {
            string interpreter = Path.GetFullPath(status.PythonExecutable).ToUpperInvariant();
            string cacheKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{interpreter}|{File.GetLastWriteTimeUtc(status.PythonExecutable).Ticks}|{OsamVersion}|{OnnxRuntimeVersion}")));
            packagesDirectory = Path.Combine(_root, "auto-label", "deps", cacheKey);
            if (Directory.Exists(packagesDirectory) &&
                await CheckAutoAnnotationAsync(status, log, ct, packagesDirectory)) return packagesDirectory;
        }
        if (await CheckAutoAnnotationAsync(status, log, ct)) return null;

        string? staging = packagesDirectory is null ? null : $"{packagesDirectory}-{Guid.NewGuid():N}.tmp";
        string[] packages = [$"osam=={OsamVersion}", $"onnxruntime=={OnnxRuntimeVersion}", "gdown>=6.5,<7"];
        if (staging is not null)
        {
            Directory.CreateDirectory(staging);
            packages = ["--target", staging, "--upgrade", "--only-binary=:all:", .. packages];
        }
        try
        {
            log(T("正在安装自动标注组件。首次使用需要联网。", "Installing auto-labeling components. The first use requires an internet connection."));
            string? diagnostic = null;
            void Report(string line)
            {
                if (line.Contains("error", StringComparison.OrdinalIgnoreCase)) diagnostic = line;
                log(line);
            }
            if (await InstallPipAsync(status, packages, Report, ct) != 0)
                throw new InvalidOperationException(T(
                    "自动标注组件安装失败。请检查网络和所选环境的 pip。当前组件支持 64 位 Python 3.10–3.13。",
                    "Could not install the auto-labeling components. Check the network and pip in the selected environment. These components support 64-bit Python 3.10–3.13.") +
                    (diagnostic is null ? "" : $"\n\n{diagnostic}"));

            diagnostic = null;
            if (!await CheckAutoAnnotationAsync(status, Report, ct, staging, verifyWorkerImports: staging is not null))
                throw new InvalidOperationException(T(
                    "自动标注组件安装后未能通过验证。",
                    "The auto-labeling components failed verification after installation.") +
                    (diagnostic is null ? "" : $"\n\n{diagnostic}"));
            if (staging is not null && packagesDirectory is not null)
            {
                ct.ThrowIfCancellationRequested();
                if (Directory.Exists(packagesDirectory)) Directory.Delete(packagesDirectory, recursive: true);
                Directory.Move(staging, packagesDirectory);
            }
            return packagesDirectory;
        }
        finally
        {
            if (staging is not null)
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task<bool> CheckAutoAnnotationAsync(EnvironmentStatus status, Action<string> log, CancellationToken ct,
        string? packagesDirectory = null, bool verifyWorkerImports = false)
    {
        const string probe = """
            import sys
            from importlib.metadata import PackageNotFoundError, version
            from packaging.version import Version

            try:
                if (version('osam'), version('onnxruntime')) != tuple(sys.argv[1:3]):
                    sys.exit(1)
                if not Version('6.5') <= Version(version('gdown')) < Version('7'):
                    sys.exit(1)
            except PackageNotFoundError:
                sys.exit(1)

            if len(sys.argv) > 3:
                import cv2
                import torch
                import ultralytics
            import gdown
            import onnxruntime
            import osam
            if 'CPUExecutionProvider' not in onnxruntime.get_available_providers():
                sys.exit(1)
            """;
        var start = CreatePythonStartInfo(status, ["-c", probe, OsamVersion, OnnxRuntimeVersion]);
        if (packagesDirectory is not null)
            start.Environment["PYTHONPATH"] = packagesDirectory;
        if (verifyWorkerImports) start.ArgumentList.Add("--check-worker");
        return await RunAsync(start, log, ct) == 0;
    }

    public static ProcessStartInfo CreatePythonStartInfo(EnvironmentStatus status, IEnumerable<string> arguments) =>
        CreatePythonStartInfo(status, arguments, verificationDirectory: null);

    private static ProcessStartInfo CreatePythonStartInfo(EnvironmentStatus status, IEnumerable<string> arguments, string? verificationDirectory)
    {
        var start = CreateProcess(status.PythonExecutable, arguments);
        start.WorkingDirectory = verificationDirectory ?? status.Root;
        if (verificationDirectory is null)
            SetTemporaryDirectory(start, status.Root);
        else
        {
            start.Environment["TEMP"] = verificationDirectory;
            start.Environment["TMP"] = verificationDirectory;
        }
        start.Environment["PATH"] = CondaPath(status.Prefix, start.Environment["PATH"]);
        start.Environment["CONDA_PREFIX"] = status.Prefix;
        start.Environment["CONDA_DEFAULT_ENV"] = Path.GetFileName(status.Prefix);
        start.Environment.Remove("PYTHONHOME");
        start.Environment.Remove("PYTHONPATH");
        start.Environment.Remove("VIRTUAL_ENV");
        start.Environment["PYTHONUTF8"] = "1";
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["PYTHONNOUSERSITE"] = "1";
        start.Environment["YOLOHELPER_LANGUAGE"] = IsChinese ? "zh" : "en";
        start.Environment["YOLO_CONFIG_DIR"] = Path.Combine(verificationDirectory ?? status.Root, "ultralytics-settings");
        start.Environment["YOLO_AUTOINSTALL"] = "false";
        start.Environment["ULTRALYTICS_SAFE_LOAD"] = "1";
        if (verificationDirectory is not null || !status.IsManaged)
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        if (verificationDirectory is not null)
        {
            start.Environment["YOLO_OFFLINE"] = "true";
            start.Environment["YOLO_VERBOSE"] = "false";
            start.Environment["MPLCONFIGDIR"] = verificationDirectory;
        }
        return start;
    }

    private async Task<EnvironmentStatus?> GetReadyStatusAsync(string conda, Action<string> log, CancellationToken ct)
    {
        var status = new EnvironmentStatus(_root, conda, _prefix, "cpu", string.Empty);
        ProbeResult? probe = await ProbeAsync(status, true, log, ct);
        if (probe is null || probe.Python != "3.11" || probe.Ultralytics != UltralyticsVersion ||
            !SupportedWheels.Any(wheel => Matches(wheel, probe)))
        {
            return null;
        }

        string compute = probe.Device == "cpu" ? "CPU" : $"{probe.Name} · CUDA {probe.Cuda}";
        if (probe.Device == "cpu" && probe.Cuda.Length > 0)
            log(T("CUDA 当前不可用，已切换到 CPU。", "CUDA is unavailable. Switched to CPU."));
        return status with { Device = probe.Device, Checks = probe.Checks, Description = $"{compute} · Python {probe.Python} · PyTorch {probe.Torch} · torchvision {probe.Vision} · Ultralytics {probe.Ultralytics}" };
    }

    private static bool Matches(Wheel wheel, ProbeResult probe) =>
        probe.Cuda == wheel.Cuda && probe.Torch == $"{wheel.Torch}+{wheel.Tag}" &&
        probe.Vision == $"{wheel.Vision}+{wheel.Tag}";

    private static bool Accepts(Wheel wheel, ProbeResult? probe) =>
        probe is not null && Matches(wheel, probe) && (wheel.Cuda.Length == 0 || probe.Device != "cpu");

    private async Task<ProbeResult?> ProbeAsync(EnvironmentStatus status, bool checkUltralytics, Action<string> log,
        CancellationToken ct)
    {
        string packages = Path.Combine(status.Prefix, "Lib", "site-packages");
        if (!File.Exists(status.PythonExecutable) || !checkUltralytics && !Directory.Exists(Path.Combine(packages, "torch")))
            return null;

        PackageVersions? versions = null;
        ProbeResult? result = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        string scratch = Directory.CreateTempSubdirectory("YoloHelper-probe-").FullName;
        try
        {
            string mode = !status.IsManaged ? "external" : checkUltralytics ? "ready" : "torch";
            int code = await RunAsync(CreatePythonStartInfo(status, ["-S", "-c", ProbeScript, mode, UltralyticsVersion, .. ModelWeights.Families], scratch),
                line =>
                {
                    const string marker = "YOLOSTUDIO_PROBE=";
                    const string inventory = "YOLOHELPER_VERSIONS=";
                    if (line.StartsWith(inventory, StringComparison.Ordinal))
                        versions = JsonSerializer.Deserialize<PackageVersions>(line[inventory.Length..]);
                    else if (line.StartsWith(marker, StringComparison.Ordinal))
                        result = JsonSerializer.Deserialize<ProbeResult>(line[marker.Length..]);
                    else
                        log(line);
                }, timeout.Token);
            if (code == 0 && result?.Checks is { } checks)
                log(checks.Report(result.Device));
            return code == 0 ? result : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log(T("Python 环境验证超时。", "Python environment verification timed out."));
            return null;
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            log(T($"无法启动所选环境中的 Python · {error.Message}", $"Could not start Python in the selected environment · {error.Message}"));
            return null;
        }
        finally
        {
            if (checkUltralytics && !ct.IsCancellationRequested && versions is not null)
                RecordVersions(status, versions, log);
            try { Directory.Delete(scratch, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal string? DriverAdvice { get; private set; }

    private async Task<Wheel[]> GetWheelCandidatesAsync(Action<string> log, CancellationToken ct)
    {
        DriverAdvice = null;
        if (Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES") is "-1" or "")
        {
            log(T("当前会话使用 CPU。", "This session uses the CPU."));
            return CpuWheels;
        }

        string? smi = new[]
        {
            Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
        }.Concat(PathEntries("nvidia-smi.exe")).FirstOrDefault(File.Exists);

        var devices = new List<Gpu>();
        if (smi is not null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                foreach (string query in new[] { "driver_version,compute_cap,name", "driver_version,name" })
                {
                    int code = await RunAsync(CreateProcess(smi, [$"--query-gpu={query}", "--format=csv,noheader,nounits"]),
                        line =>
                        {
                            string[] fields = line.Split(',', StringSplitOptions.TrimEntries);
                            if (fields.Length >= 2 && Version.TryParse(fields[0], out Version? driver))
                            {
                                int? compute = fields.Length >= 3 && Version.TryParse(fields[1], out Version? capability)
                                    ? capability.Major : null;
                                devices.Add(new Gpu(driver, compute, string.Join(", ", fields.Skip(fields.Length >= 3 ? 2 : 1))));
                            }
                        }, timeout.Token);
                    if (code == 0 && devices.Count > 0)
                        break;
                    devices.Clear();
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                log(T("NVIDIA 驱动查询超时，将使用 CPU。", "The NVIDIA driver query timed out. Using CPU."));
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                log(T($"无法查询 NVIDIA 驱动 · {error.Message}", $"Could not query the NVIDIA driver · {error.Message}"));
            }
        }

        foreach (Gpu gpu in devices)
            log(T(
                $"检测到 {gpu.Name} · 驱动 {gpu.Driver.Major}.{gpu.Driver.Minor:D2}",
                $"Detected {gpu.Name} · driver {gpu.Driver.Major}.{gpu.Driver.Minor:D2}"));

        IEnumerable<Wheel> cuda = devices.Any(gpu => gpu.ComputeMajor is >= 10)
            ? new[] { Cuda128, Cuda126, Cuda118 }
            : new[] { Cuda126, Cuda128, Cuda118 };
        Wheel[] choices = cuda.Where(wheel => devices.Any(gpu => gpu.Driver >= wheel.MinimumDriver &&
            (gpu.ComputeMajor is null || gpu.ComputeMajor >= wheel.MinimumComputeMajor) &&
            (wheel == Cuda128 || gpu.ComputeMajor is null or < 10))).Concat(CpuWheels).ToArray();

        if (choices.Length == CpuWheels.Length)
        {
            if (devices.Any(g => g.ComputeMajor is >= 5 && g.Driver < (g.ComputeMajor >= 10 ? Cuda128 : Cuda118).MinimumDriver))
                DriverAdvice = T("请更新 NVIDIA 驱动后重新检测，当前可用 CPU。", "Update the NVIDIA driver and check again. CPU is available.");
            log(DriverAdvice ?? T("当前显卡或驱动未匹配到 CUDA 版本，使用 CPU。", "No supported CUDA version matches this GPU or driver. Using CPU."));
        }
        return choices;
    }

    private async Task<string> FindOrInstallCondaAsync(Action<string> log, CancellationToken ct, Action<string, int?> progress)
    {
        foreach (string existing in FindCondaExecutables())
        {
            if (await CondaRespondsAsync(existing, log, ct))
            {
                log(T($"使用现有 Miniconda · {BaseFromExecutable(existing)}", $"Using existing Miniconda · {BaseFromExecutable(existing)}"));
                return existing;
            }
        }

        return await InstallMinicondaAsync(log, ct, progress);
    }

    private async Task<string> InstallMinicondaAsync(Action<string> log, CancellationToken ct, Action<string, int?> progress)
    {
        ClaimDirectory(_managedConda);
        PreservePartialDirectory(_managedConda);
        string installer = Path.Combine(_downloads, InstallerName);
        if (!await HashMatchesAsync(installer, InstallerHash, ct))
        {
            installer = AutomaticInstallerPath(InstallerName);
            if (!await HashMatchesAsync(installer, InstallerHash, ct))
            {
                string downloading = T("正在下载 Miniconda", "Downloading Miniconda");
                progress(downloading, null);
                await DownloadWithFallbackAsync([$"https://mirrors.tuna.tsinghua.edu.cn/anaconda/miniconda/{InstallerName}",
                    $"https://repo.anaconda.com/miniconda/{InstallerName}"], installer, InstallerHash, log, ct,
                    value => progress(downloading, value));
            }
        }

        string installing = T("正在为当前用户安装 Miniconda", "Installing Miniconda for the current user");
        progress(installing, null);
        log(installing);
        var start = CreateProcess(installer, []);
        start.WorkingDirectory = _root;
        SetTemporaryDirectory(start, _root);
        start.Environment["CONDA_REGISTER_ENVS"] = "false";
        Encoding installerEncoding = CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.InstalledUICulture.TextInfo.OEMCodePage)
            ?? Encoding.UTF8;
        start.StandardOutputEncoding = installerEncoding;
        start.StandardErrorEncoding = installerEncoding;
        // NSIS requires the unquoted install directory at the end of its command line.
        start.Arguments = $"/InstallationType=JustMe /AddToPath=0 /RegisterPython=0 /NoRegistry=1 /NoShortcuts=1 /S /D={_managedConda}";
        string executable = ExecutableFromBase(_managedConda);
        if (await RunAsync(start, log, ct) != 0 || !File.Exists(executable) || !await CondaRespondsAsync(executable, log, ct))
            throw new InvalidOperationException(T(
                $"Miniconda 安装失败。请检查目录写入权限后重试。{_managedConda}",
                $"Miniconda installation failed. Check directory write permissions and try again. {_managedConda}"));

        return executable;
    }

    private async Task<bool> CondaRespondsAsync(string executable, Action<string> log, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            Version? version = null;
            int code = await RunAsync(CreateCondaStartInfo(executable, ["--version"]), line =>
            {
                log(line);
                if (line.StartsWith("conda ", StringComparison.Ordinal) && Version.TryParse(line[6..], out Version? detected))
                    version = detected;
            }, timeout.Token);
            return code == 0 && version is not null && version >= new Version(23, 11);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log(T($"Conda 版本查询超时 · {executable}", $"Conda version query timed out · {executable}"));
            return false;
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            log(T($"无法启动 Conda · {error.Message}", $"Could not start Conda · {error.Message}"));
            return false;
        }
    }

    private async Task EnsurePythonAsync(string conda, Action<string> log, CancellationToken ct)
    {
        ClaimDirectory(_prefix);
        var status = new EnvironmentStatus(_root, conda, _prefix, "cpu", string.Empty);
        var python = new StringBuilder();
        try
        {
            if (File.Exists(Path.Combine(_prefix, "python.exe")) &&
                await RunAsync(CreatePythonStartInfo(status, ["-c", "import sys, pip; print('.'.join(map(str, sys.version_info[:2])))"]),
                    line => python.AppendLine(line), ct) == 0 && python.ToString().Trim() == "3.11")
            {
                return;
            }
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            log(T($"正在修复内置环境中的 Python · {error.Message}", $"Repairing Python in the selected environment · {error.Message}"));
        }

        log(T("正在准备内置环境 · Python 3.11", "Preparing the managed environment · Python 3.11"));
        string condaMetadata = Path.Combine(BaseFromExecutable(conda), "conda-meta");
        bool hasLibmamba = Directory.Exists(condaMetadata) &&
            Directory.EnumerateFiles(condaMetadata, "conda-libmamba-solver-*.json").Any();

        log(T($"正在使用清华 conda-forge 镜像 · {TsinghuaCondaChannel}", $"Using the Tsinghua conda-forge mirror · {TsinghuaCondaChannel}"));
        if (await CreateOrRepairPythonAsync(conda, TsinghuaCondaChannel, hasLibmamba, log, ct) == 0)
            return;

        ct.ThrowIfCancellationRequested();
        log(T(
            $"清华 conda-forge 镜像安装失败，正在使用官方源重试 · {CondaChannel}",
            $"The Tsinghua conda-forge mirror failed. Retrying with the official channel · {CondaChannel}"));
        if (await CreateOrRepairPythonAsync(conda, CondaChannel, hasLibmamba, log, ct) != 0)
            throw new InvalidOperationException(T(
                "创建内置环境失败。清华镜像和 conda-forge 官方源均未完成安装，请查看部署日志中的具体错误。",
                "Could not create the managed environment. Installation failed with both the Tsinghua mirror and the official conda-forge channel. See the deployment log for details."));
    }

    private Task<int> CreateOrRepairPythonAsync(string conda, string channel, bool hasLibmamba, Action<string> log, CancellationToken ct)
    {
        bool existing = File.Exists(Path.Combine(_prefix, "conda-meta", "history"));
        if (!existing)
            PreservePartialDirectory(_prefix);
        var arguments = new List<string>();
        if (!hasLibmamba)
            arguments.Add("--no-plugins");
        arguments.AddRange(
        [
            existing ? "install" : "create", "--yes", "--quiet", "--prefix", _prefix,
            "--solver", hasLibmamba ? "libmamba" : "classic", "--override-channels", "--channel", channel,
            "python=3.11", "pip", "vc14_runtime",
        ]);
        if (existing)
            arguments.Add("--force-reinstall");
        return RunAsync(CreateCondaStartInfo(conda, arguments), log, ct);
    }

    private ProcessStartInfo CreateCondaStartInfo(string executable, IEnumerable<string> arguments)
    {
        var start = CreateProcess(executable, arguments);
        string condaBase = BaseFromExecutable(executable);
        start.WorkingDirectory = _root;
        SetTemporaryDirectory(start, _root);
        start.Environment["PATH"] = CondaPath(condaBase, start.Environment["PATH"]);
        start.Environment.Remove("PYTHONHOME");
        start.Environment.Remove("PYTHONPATH");
        start.Environment["PYTHONUTF8"] = "1";
        start.Environment["PYTHONNOUSERSITE"] = "1";
        start.Environment["CONDA_PKGS_DIRS"] = CacheDirectory("conda");
        start.Environment["CONDA_ENVS_PATH"] = Path.GetDirectoryName(_prefix);
        start.Environment["CONDA_REGISTER_ENVS"] = "false";
        start.Environment["CONDA_OFFLINE"] = "false";
        start.Environment["CONDA_REMOTE_CONNECT_TIMEOUT_SECS"] = "20";
        start.Environment["CONDA_REMOTE_READ_TIMEOUT_SECS"] = "120";
        start.Environment["CONDA_REMOTE_MAX_RETRIES"] = "2";
        return start;
    }

    private static void SetTemporaryDirectory(ProcessStartInfo start, string root)
    {
        string temporary = Path.Combine(root, "temp");
        Directory.CreateDirectory(temporary);
        start.Environment["TEMP"] = temporary;
        start.Environment["TMP"] = temporary;
    }

    private IEnumerable<string> FindCondaExecutables()
    {
        var candidates = new[]
        {
            ExecutableFromBase(_managedConda),
            Environment.GetEnvironmentVariable("CONDA_EXE"),
            ExecutableFromBase(Environment.GetEnvironmentVariable("CONDA_PREFIX")),
            ExecutableFromBase(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "miniconda3")),
            ExecutableFromBase(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "miniconda3")),
            ExecutableFromBase(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "miniconda3")),
            ExecutableFromBase(Path.Combine(Path.GetPathRoot(_root)!, "miniconda3")),
        }.Concat(PathEntries("conda.exe")).Concat(PathEntries("conda.bat").Select(batch =>
            Path.GetDirectoryName(Path.GetDirectoryName(batch)) is string root ? ExecutableFromBase(root) : null))
          .Concat(RegisteredMinicondaHomes().Select(ExecutableFromBase));

        return candidates.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Where(executable =>
            Path.IsPathFullyQualified(executable) && File.Exists(executable) && IsMiniconda(BaseFromExecutable(executable)));
    }

    private static IEnumerable<string> RegisteredMinicondaHomes()
    {
        if (!OperatingSystem.IsWindows())
            yield break;

        const string uninstallPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using RegistryKey? apps = hive.OpenSubKey(uninstallPath);
            if (apps is null)
                continue;

            foreach (string name in apps.GetSubKeyNames())
            {
                using RegistryKey? app = apps.OpenSubKey(name);
                if (app?.GetValue("DisplayName") is not string display || !display.StartsWith("Miniconda", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (app.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
                    yield return location.Trim('"');
                else if (app.GetValue("DisplayIcon") is string icon && Path.GetDirectoryName(icon.Trim('"')) is string home)
                    yield return home;
            }
        }
    }

    private static bool IsMiniconda(string root)
    {
        if (Path.GetFileName(root).Contains("miniconda", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            return File.ReadLines(Path.Combine(root, "conda-meta", "history")).Take(4)
                .Any(line => line.Contains("miniconda", StringComparison.OrdinalIgnoreCase));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string BaseFromExecutable(string executable)
    {
        string directory = Path.GetDirectoryName(executable)!;
        return Path.GetFileName(directory).Equals("Scripts", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(directory) ?? directory : directory;
    }

    private static string ExecutableFromBase(string? root) =>
        string.IsNullOrWhiteSpace(root) ? string.Empty : Path.Combine(root, "Scripts", "conda.exe");

    private static IEnumerable<string> PathEntries(string name) => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(directory => directory.Trim('"')).Where(Path.IsPathFullyQualified).Select(directory => Path.Combine(directory, name));

    private static string CondaPath(string prefix, string? path) => string.Join(Path.PathSeparator,
        new[] { prefix, Path.Combine(prefix, "Library", "mingw-w64", "bin"), Path.Combine(prefix, "Library", "usr", "bin"),
            Path.Combine(prefix, "Library", "bin"), Path.Combine(prefix, "Scripts"), Path.Combine(prefix, "bin"), path });

    private static string OwnerMarker(string directory) => directory + ".yolostudio-owned";

    private static void ClaimDirectory(string directory)
    {
        if (File.Exists(OwnerMarker(directory)))
            return;
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException(T(
                $"目录内已有其他环境。请选择另一个安装目录。{directory}",
                $"This directory already contains another environment. Choose a different installation directory. {directory}"));

        Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
        using var marker = File.Open(OwnerMarker(directory), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    private static void PreservePartialDirectory(string directory)
    {
        if (Directory.Exists(directory))
            Directory.Move(directory, $"{directory}.incomplete-{Guid.NewGuid():N}");
    }

    private async Task<string> GetUltralyticsArchiveAsync(Action<string> log, CancellationToken ct, Action<int> progress)
    {
        string appDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string sibling = Path.Combine(Directory.GetParent(appDirectory)?.FullName ?? appDirectory, ArchiveName);
        string cache = Path.Combine(_downloads, ArchiveName);
        foreach (string candidate in new[] { sibling, Path.Combine(appDirectory, ArchiveName), cache }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(candidate))
                continue;
            try
            {
                if (await HashMatchesAsync(candidate, ArchiveHash, ct))
                {
                    log(T($"使用已校验的 Ultralytics 源码包 · {candidate}", $"Using the verified Ultralytics source archive · {candidate}"));
                    return candidate;
                }
                log(T($"Ultralytics 源码包校验失败 · {candidate}", $"Ultralytics source archive verification failed · {candidate}"));
            }
            catch (IOException error)
            {
                log(T($"无法读取源码包 · {error.Message}", $"Could not read the source archive · {error.Message}"));
            }
            catch (UnauthorizedAccessException error)
            {
                log(T($"无法读取源码包 · {error.Message}", $"Could not read the source archive · {error.Message}"));
            }
        }

        // Keep the archive inside the assembly so older delta updaters can install it too.
        await using var bundled = typeof(EnvironmentService).Assembly.GetManifestResourceStream($"YoloHelper.{ArchiveName}");
        if (bundled is not null)
        {
            var partial = $"{cache}.{Guid.NewGuid():N}.partial";
            try
            {
                await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 128 * 1024, useAsync: true))
                    await bundled.CopyToAsync(output, ct);
                if (await HashMatchesAsync(partial, ArchiveHash, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    File.Move(partial, cache, true);
                    log(T($"已使用内置 Ultralytics 源码包，SHA-256 校验通过 · {ArchiveName}",
                        $"Using bundled Ultralytics source archive, SHA-256 verified · {ArchiveName}"));
                    return cache;
                }
            }
            finally { File.Delete(partial); }
        }

        log(T("内置源码包缺失或未通过校验，正在尝试联网获取。",
            "The bundled archive is missing or invalid. Trying online sources."));
        await DownloadWithFallbackAsync(GitHubSources(OfficialArchive, OfficialArchiveDownload), cache,
            ArchiveHash, log, ct, progress);
        return cache;
    }

    internal static string[] GitHubSources(string url, string? direct = null) =>
    [
        direct ?? url, $"https://gh-proxy.org/{url}", $"https://v4.gh-proxy.org/{url}",
        $"https://cdn.gh-proxy.org/{url}", $"https://v6.gh-proxy.org/{url}"
    ];

    private static async Task DownloadWithFallbackAsync(string[] sources, string destination,
        string expectedHash, Action<string> log, CancellationToken ct, Action<int> progress)
    {
        if (destination.EndsWith(".whl", StringComparison.OrdinalIgnoreCase))
            sources = await RankSourcesAsync(sources, log, ct);
        for (int i = 0; i < sources.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadAsync(sources[i], destination, expectedHash, log, ct, progress);
                return;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && i + 1 < sources.Length &&
                error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                string next = new Uri(sources[i + 1]).Host;
                log(T($"下载失败，切换到 {next} · {error.Message}",
                    $"Download failed. Switching to {next} · {error.Message}"));
                progress(0);
            }
        }
    }

    private static async Task DownloadAsync(string url, string destination, string expectedHash, Action<string> log,
        CancellationToken ct, Action<int>? progress = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var idleTimeout = TimeSpan.FromMinutes(2);
        bool resume = destination.EndsWith(".whl", StringComparison.OrdinalIgnoreCase);
        string partial = destination + (resume ? ".partial" : $".{Guid.NewGuid():N}.partial");
        UpdateInstaller.EnsurePlainPath(partial);
        long offset = resume && File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (resume && offset == 0 && File.Exists(partial)) File.Delete(partial);
        if (offset > 0 && await HashMatchesAsync(partial, expectedHash, ct))
        {
            ct.ThrowIfCancellationRequested();
            File.Move(partial, destination, true);
            progress?.Invoke(100);
            return;
        }
        log(T(
            $"正在下载 · {Path.GetFileName(destination)} · {new Uri(url).Host}",
            $"Downloading · {Path.GetFileName(destination)} · {new Uri(url).Host}"));
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("YoloHelper/1.0");
            if (offset > 0) request.Headers.Range = new(offset, null);
            using HttpResponseMessage response = await Downloader.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
            {
                response.Dispose();
                File.Delete(partial);
                await DownloadAsync(url, destination, expectedHash, log, ct, progress);
                return;
            }
            response.EnsureSuccessStatusCode();
            if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.From != offset || range.Unit != "bytes" || range.Length is null || range.To != range.Length - 1)
                    throw new InvalidDataException(T("下载分段不匹配。", "Invalid download range."));
                log(T($"正在续传 · {offset / 1048576d:N1} MB", $"Resuming from {offset / 1048576d:N1} MB"));
            }
            else
            {
                if (offset > 0) File.Delete(partial);
                offset = 0;
            }
            timeout.CancelAfter(idleTimeout);
            await using (Stream source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var output = new FileStream(partial, offset > 0 ? FileMode.Append : FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
            {
                byte[] buffer = new byte[128 * 1024];
                long total = response.Content.Headers.ContentLength is long length ? length + offset : 0;
                long received = offset;
                int lastPercent = -1;
                while (true)
                {
                    timeout.CancelAfter(idleTimeout);
                    int count = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                    if (count == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                    received += count;
                    if (total <= 0) continue;
                    int percent = Math.Min(100, (int)(100d * received / total));
                    if (percent == lastPercent) continue;
                    progress?.Invoke(percent);
                    if (percent / 10 > Math.Max(0, lastPercent) / 10)
                        log(T($"下载进度 · {Path.GetFileName(destination)} · {percent}%",
                            $"Download progress · {Path.GetFileName(destination)} · {percent}%"));
                    lastPercent = percent;
                }
            }

            if (!await HashMatchesAsync(partial, expectedHash, ct))
            {
                File.Delete(partial);
                if (offset > 0)
                {
                    await DownloadAsync(url, destination, expectedHash, log, ct, progress);
                    return;
                }
                throw new InvalidDataException(T(
                    $"下载文件的 SHA-256 校验失败 · {Path.GetFileName(destination)}",
                    $"Download failed the SHA-256 check · {Path.GetFileName(destination)}"));
            }
            ct.ThrowIfCancellationRequested();
            File.Move(partial, destination, true);
            log(T($"下载完成，SHA-256 校验通过 · {Path.GetFileName(destination)}", $"Download complete. SHA-256 verified · {Path.GetFileName(destination)}"));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException(T($"下载连接超时 · {new Uri(url).Host}", $"Download connection timed out · {new Uri(url).Host}"));
        }
        finally
        {
            if (!resume && File.Exists(partial)) File.Delete(partial);
        }
    }

    private static async Task<bool> HashMatchesAsync(string path, string expectedHash, CancellationToken ct)
    {
        if (!File.Exists(path))
            return false;
        await using FileStream input = File.OpenRead(path);
        byte[] sha256 = await SHA256.HashDataAsync(input, ct);
        return string.Equals(Convert.ToHexString(sha256), expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<int> InstallPipAsync(EnvironmentStatus status, string[] packages, Action<string> log, CancellationToken ct)
    {
        log(T("正在使用清华大学 PyPI 镜像安装 Python 依赖。", "Installing Python dependencies using the Tsinghua University PyPI mirror."));
        int exitCode = await RunPipAsync(status, TsinghuaPyPi, packages, log, ct);
        if (exitCode == 0) return exitCode;

        log(T(
            $"清华 PyPI 镜像安装失败，正在使用 PyPI 官方源重试 · {PyPi}",
            $"Installation from the Tsinghua PyPI mirror failed. Retrying with the official PyPI index · {PyPi}"));
        return await RunPipAsync(status, PyPi, packages, log, ct);
    }

    private Task<int> RunPipAsync(EnvironmentStatus status, string index, string[] packages, Action<string> log, CancellationToken ct)
    {
        string[] pip =
        [
            "-m", "pip", "--isolated", "--disable-pip-version-check", "--no-input", "--timeout", "60", "--retries", "2",
            "--cache-dir", CacheDirectory("pip"), "install", "--index-url", index, "--prefer-binary", "--progress-bar", "off",
        ];
        var start = CreatePythonStartInfo(status, pip.Concat(packages));
        start.Environment["PIP_CONFIG_FILE"] = "NUL";
        return RunAsync(start, log, ct);
    }

    private static ProcessStartInfo CreateProcess(string executable, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    private static async Task<int> RunAsync(ProcessStartInfo startInfo, Action<string> log, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException(T(
            $"无法启动 {startInfo.FileName}",
            $"Could not start {startInfo.FileName}"));
        using CancellationTokenRegistration cancel = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        Task output = ReadLinesAsync(process.StandardOutput, log, ct);
        Task errors = ReadLinesAsync(process.StandardError, log, ct);
        await Task.WhenAll(process.WaitForExitAsync(ct), output, errors);
        return process.ExitCode;
    }

    private static async Task ReadLinesAsync(StreamReader stream, Action<string> log, CancellationToken ct)
    {
        while (await stream.ReadLineAsync(ct) is string line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                log(line);
        }
    }

    private sealed record Wheel(string Tag, string Torch, string Vision, string Cuda, Version MinimumDriver, int MinimumComputeMajor,
        string TorchSha256, string VisionSha256, string? TorchPyPiPath = null, string? VisionPyPiPath = null)
    {
        public string DisplayName => Cuda.Length == 0 ? "CPU" : $"CUDA {Cuda}";

        public WheelPackage[] Packages() =>
        [
            Package("torch", Torch, TorchSha256, TorchPyPiPath),
            Package("torchvision", Vision, VisionSha256, VisionPyPiPath)
        ];

        private WheelPackage Package(string package, string version, string hash, string? pyPiPath)
        {
            string build = pyPiPath is null ? $"{version}+{Tag}" : version;
            string fileName = $"{package}-{build}{WindowsWheelSuffix}";
            string escapedName = Uri.EscapeDataString(fileName);
            if (pyPiPath is not null)
            {
                string path = $"{pyPiPath}/{escapedName}";
                return new WheelPackage(fileName, hash,
                    [$"https://pypi.tuna.tsinghua.edu.cn{path}", $"https://mirrors.cloud.tencent.com/pypi{path}",
                     $"https://files.pythonhosted.org{path}"]);
            }

            string wheelPath = $"/{Tag}/{escapedName}";
            string official = $"https://download.pytorch.org/whl{wheelPath}";
            string officialAlternate = $"https://download-r2.pytorch.org/whl{wheelPath}";
            string sjtuMirror = $"https://mirror.sjtu.edu.cn/pytorch-wheels{wheelPath}";
            string[] sources = Tag switch
            {
                "cpu" => [sjtuMirror, $"https://mirrors.nju.edu.cn/pytorch/whl{wheelPath}", official, officialAlternate],
                "cu128" => [sjtuMirror, $"https://mirrors.aliyun.com/pytorch-wheels{wheelPath}", official, officialAlternate],
                "cu126" or "cu118" => [sjtuMirror, official, officialAlternate],
                _ => [official, officialAlternate]
            };
            return new WheelPackage(fileName, hash, sources);
        }
    }

    private sealed record Gpu(Version Driver, int? ComputeMajor, string Name);

    private sealed record ProbeResult(string Python, string Torch, string Vision, string Cuda,
        string Device, string Name, string Ultralytics, ModelChecks? Checks);
}
