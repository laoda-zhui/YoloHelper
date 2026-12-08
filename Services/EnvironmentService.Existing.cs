namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    public async Task<EnvironmentStatus?> VerifyAsync(Action<string> log, CancellationToken ct, string? existingPython = null,
        bool searchRegistered = false)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(existingPython))
        {
            string python = ResolvePython(existingPython);
            if (string.Equals(Path.GetDirectoryName(python), _prefix, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(OwnerMarker(_prefix)))
            {
                return await VerifyManagedAsync(log, ct)
                    ?? throw new InvalidOperationException(T(
                        "YoloHelper 管理的环境未通过检测，可使用一键部署修复。",
                        "The managed YoloHelper environment failed verification. Select Install environment to repair it."));
            }

            return await VerifyExistingPythonAsync(python, log, ct, reportFailure: true);
        }

        EnvironmentStatus? managed = await VerifyManagedAsync(log, ct);
        if (managed is not null) return managed;

        var checkedPythons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(OwnerMarker(_prefix))) checkedPythons.Add(Path.Combine(_prefix, "python.exe"));
        foreach (string prefix in LocalCondaPrefixes())
        {
            ct.ThrowIfCancellationRequested();
            string python = Path.Combine(prefix, "python.exe");
            if (!File.Exists(python) || !checkedPythons.Add(python)) continue;

            EnvironmentStatus? detected = await VerifyExistingPythonAsync(python, log, ct);
            if (detected is not null) return detected;
        }

        if (searchRegistered)
        {
            foreach (ExistingEnvironmentCandidate candidate in await DiscoverExistingAsync(log, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (!checkedPythons.Add(candidate.PythonExecutable)) continue;
                var detected = await VerifyExistingPythonAsync(candidate.PythonExecutable, log, ct);
                if (detected is not null) return detected;
            }
        }
        return null;
    }

    private async Task<EnvironmentStatus?> VerifyExistingPythonAsync(string python, Action<string> log, CancellationToken ct,
        bool reportFailure = false)
    {
        string prefix = Path.GetDirectoryName(python)!;
        if (Path.GetFileName(prefix).Equals("Scripts", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(prefix) is { } parent && File.Exists(Path.Combine(parent, "pyvenv.cfg")))
            prefix = parent;

        var status = new EnvironmentStatus(_root, string.Empty, prefix, "cpu", string.Empty)
        {
            IsManaged = false,
            PythonExecutable = python,
        };
        log(T($"正在离线检测已有环境 · {python}", $"Checking the existing environment offline · {python}"));
        string? lastDiagnostic = null;
        ProbeResult? probe = await ProbeAsync(status, checkUltralytics: true, message =>
        {
            lastDiagnostic = message;
            log(message);
        }, ct);
        if (probe is null)
        {
            string summary = T(
                "需要 Python 3.10+、PyTorch 2.6+、兼容的 torchvision 和 Ultralytics 8.4.230+。",
                "Requires Python 3.10+, PyTorch 2.6+, a compatible torchvision version, and Ultralytics 8.4.230+.");
            if (reportFailure)
                throw new InvalidOperationException(T(
                    $"所选 Python 环境未通过检测。{summary}\n{lastDiagnostic}",
                    $"The selected Python environment failed verification. {summary}\n{lastDiagnostic}").TrimEnd());
            log(T($"已有环境未通过检测。{summary}", $"The existing environment failed verification. {summary}"));
            return null;
        }

        string compute = probe.Device == "cpu" ? "CPU" : $"{probe.Name} · CUDA {probe.Cuda}";
        if (probe.Device == "cpu" && probe.Cuda.Length > 0)
            log(T("已有环境的 CUDA 当前不可用，将使用 CPU。", "CUDA is unavailable in the existing environment. Using CPU."));
        return status with
        {
            Device = probe.Device,
            Description = T(
                $"已有环境 · {compute} · Python {probe.Python} · PyTorch {probe.Torch} · Ultralytics {probe.Ultralytics}",
                $"Existing environment · {compute} · Python {probe.Python} · PyTorch {probe.Torch} · Ultralytics {probe.Ultralytics}"),
        };
    }

    private IEnumerable<string> LocalCondaPrefixes()
    {
        yield return _prefix;

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string registry = Path.Combine(userProfile, ".conda", "environments.txt");
        string[] registered;
        try { registered = File.Exists(registry) ? File.ReadAllLines(registry) : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { registered = []; }

        var known = registered
            .Append(Environment.GetEnvironmentVariable("CONDA_PREFIX"))
            .Append(Path.Combine(userProfile, ".conda", "envs", "yolov8"));
        var roots = (Environment.GetEnvironmentVariable("CONDA_ENVS_PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsLocalPath)
            .Concat(FindCondaExecutables().Select(executable => Path.Combine(BaseFromExecutable(executable), "envs")));
        foreach (string? candidate in known.Concat(roots.Select(root => Path.Combine(root, "yolov8"))))
        {
            if (!IsLocalPath(candidate)) continue;
            string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate!));
            if (Path.GetFileName(prefix).Equals("yolov8", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(prefix, "conda-meta", "history")))
                yield return prefix;
        }
    }

    private static bool IsLocalPath(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        Path.GetPathRoot(path) is { Length: 3 } drive && drive[1] == ':';

    private static string ResolvePython(string path)
    {
        if (!IsLocalPath(path))
            throw new InvalidOperationException(T("请选择本地磁盘上已有环境的 python.exe。", "Choose python.exe from an existing environment on a local drive."));

        path = Path.GetFullPath(path);
        if (Directory.Exists(path))
        {
            string condaPython = Path.Combine(path, "python.exe");
            path = File.Exists(condaPython) ? condaPython : Path.Combine(path, "Scripts", "python.exe");
        }
        if (!Path.GetFileName(path).Equals("python.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidOperationException(T(
                "未找到 python.exe。请选择已有 Python 或 Miniconda 环境中的 python.exe。",
                "Could not find python.exe. Select it from an existing Python or Miniconda environment."));
        return path;
    }
}
