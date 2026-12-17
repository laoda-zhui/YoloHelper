namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    public async Task<EnvironmentStatus?> VerifyAsync(Action<string> log, CancellationToken ct, string? existingPython = null,
        bool searchRegistered = false)
    {
        Issue = null;
        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(existingPython))
        {
            string python;
            try { python = ResolvePython(existingPython); }
            catch (InvalidOperationException error)
            {
                log(error.Message);
                Issue = new(existingPython, false, T("找不到所选环境", "Selected environment unavailable"),
                    T("请重新选择 python.exe，或恢复自动检测。", "Choose python.exe again or use automatic detection."));
                return null;
            }
            if (string.Equals(Path.GetDirectoryName(python), _prefix, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(OwnerMarker(_prefix)))
                return await VerifyManagedAsync(log, ct);

            return await VerifyExistingPythonAsync(python, log, ct);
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

    private EnvironmentStatus ExistingInterpreter(string python)
    {
        string prefix = Path.GetDirectoryName(python)!;
        if (Path.GetFileName(prefix).Equals("Scripts", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(prefix) is { } parent && File.Exists(Path.Combine(parent, "pyvenv.cfg")))
            prefix = parent;

        return new EnvironmentStatus(_root, string.Empty, prefix, "cpu", string.Empty)
        {
            IsManaged = false,
            PythonExecutable = python,
        };
    }

    private async Task<EnvironmentStatus?> VerifyExistingPythonAsync(string python, Action<string> log, CancellationToken ct)
    {
        var status = ExistingInterpreter(python);
        log(T($"正在离线检测已有环境 · {python}", $"Checking the existing environment offline · {python}"));
        ProbeResult? probe = await ProbeAsync(status, true, log, ct);
        if (probe is null)
        {
            Issue ??= FailedCheck(python, false);
            return null;
        }

        string compute = probe.Device == "cpu" ? "CPU" : $"{probe.Name} · CUDA {probe.Cuda}";
        if (probe.Device == "cpu" && probe.Cuda.Length > 0)
            log(T("已有环境的 CUDA 当前不可用，将使用 CPU。", "CUDA is unavailable in the existing environment. Using CPU."));
        return status with
        {
            Device = probe.Device,
            Checks = probe.Checks,
            Description = T(
                $"已有环境 · {compute} · Python {probe.Python} · PyTorch {probe.Torch} · torchvision {probe.Vision} · Ultralytics {probe.Ultralytics}",
                $"Existing environment · {compute} · Python {probe.Python} · PyTorch {probe.Torch} · torchvision {probe.Vision} · Ultralytics {probe.Ultralytics}"),
        };
    }

    private static readonly string[] SharedNames = ["yolohelper", "yolov8"];

    internal static IEnumerable<string> WorkspacePrefixes(string root) =>
        new[] { "yolohelper", "yolohelper-managed", "yolov8", "yolov8-helper" }
            .Select(name => Path.Combine(root, "envs", name));

    private IEnumerable<string> LocalCondaPrefixes()
    {
        foreach (var path in WorkspacePrefixes(_root)) yield return path;

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string registry = Path.Combine(userProfile, ".conda", "environments.txt");
        string[] registered;
        try { registered = File.Exists(registry) ? File.ReadAllLines(registry) : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { registered = []; }

        var known = registered.Append(Environment.GetEnvironmentVariable("CONDA_PREFIX"));
        var roots = (Environment.GetEnvironmentVariable("CONDA_ENVS_PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsLocalPath)
            .Append(Path.Combine(userProfile, ".conda", "envs"))
            .Concat(FindCondaExecutables().Select(executable => Path.Combine(BaseFromExecutable(executable), "envs")));
        foreach (string? candidate in known.Concat(roots.SelectMany(root => SharedNames.Select(name => Path.Combine(root, name)))))
        {
            if (!IsLocalPath(candidate)) continue;
            string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate!));
            if (SharedNames.Contains(Path.GetFileName(prefix), StringComparer.OrdinalIgnoreCase) &&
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
