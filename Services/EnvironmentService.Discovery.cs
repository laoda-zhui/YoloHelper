using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace YoloStudio.Services;

internal sealed record ExistingEnvironmentCandidate(string PythonExecutable, string DisplayName);

public sealed partial class EnvironmentService
{
    internal Task<IReadOnlyList<ExistingEnvironmentCandidate>> DiscoverExistingAsync(Action<string> log, CancellationToken ct) =>
        Task.Run(() => DiscoverExistingCoreAsync(log, ct), ct);

    private async Task<IReadOnlyList<ExistingEnvironmentCandidate>> DiscoverExistingCoreAsync(Action<string> log, CancellationToken ct)
    {
        log(T("正在读取 Conda 环境列表。无需联网。", "Reading the Conda environment list. An internet connection is unnecessary."));
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var executables = FindExistingCondaExecutables(userProfile).ToArray();
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in WorkspacePrefixes(_root)) AddPrefix(path);
        AddPrefix(Environment.GetEnvironmentVariable("CONDA_PREFIX"));
        AddPrefix(Environment.GetEnvironmentVariable("VIRTUAL_ENV"));

        try
        {
            string registry = Path.Combine(userProfile, ".conda", "environments.txt");
            if (File.Exists(registry))
                foreach (string entry in File.ReadLines(registry)) AddPrefix(entry);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log(T("无法读取 Conda 已注册的环境列表。将继续检查已知位置。", "Could not read the list of registered Conda environments. Checking known locations."));
        }

        var condaBases = executables.Select(BaseFromExecutable).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string condaBase in condaBases) AddPrefix(condaBase);

        var roots = (Environment.GetEnvironmentVariable("CONDA_ENVS_PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(condaBases.Select(home => Path.Combine(home, "envs")))
            .Append(Path.Combine(userProfile, ".conda", "envs"))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsLocalPath(root) || !Directory.Exists(root)) continue;

            try
            {
                foreach (string child in Directory.EnumerateDirectories(root))
                {
                    if (File.Exists(Path.Combine(child, "conda-meta", "history"))) AddPrefix(child);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        if (executables.Length > 0)
        {
            string scratch = Directory.CreateTempSubdirectory("YoloHelper-conda-list-").FullName;
            try
            {
                // Conda may rewrite stale environment registrations while listing. Use a private profile for the child process.
                string profile = Directory.CreateDirectory(Path.Combine(scratch, "profiles", "probe")).FullName;
                string? config = new[] { Path.Combine(userProfile, ".condarc"), Path.Combine(userProfile, ".conda", "condarc") }
                    .FirstOrDefault(File.Exists);
                foreach (string executable in executables)
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (string entry in await ListCondaEnvironmentsAsync(executable, scratch, profile, config, log, ct)) AddPrefix(entry);
                }
            }
            finally
            {
                try { Directory.Delete(scratch, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }

        var candidates = new List<ExistingEnvironmentCandidate>();
        foreach (string prefix in prefixes.Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            string python = Path.Combine(prefix, "python.exe");
            if (!File.Exists(python) && File.Exists(Path.Combine(prefix, "pyvenv.cfg")))
                python = Path.Combine(prefix, "Scripts", "python.exe");
            if (!File.Exists(python)) continue;

            string packages = Path.Combine(prefix, "Lib", "site-packages");
            if (!HasDistribution(packages, "ultralytics") && !HasDistribution(packages, "torch") &&
                !SharedNames.Contains(Path.GetFileName(prefix), StringComparer.OrdinalIgnoreCase)) continue;

            string name = Path.GetFileName(prefix);
            candidates.Add(new ExistingEnvironmentCandidate(python, $"{name} · {prefix}"));
        }

        log(T($"找到 {candidates.Count} 个包含 YOLO 依赖的环境。", $"Found {candidates.Count} environments with YOLO dependencies."));
        return candidates;

        void AddPrefix(string? path)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsLocalPath(path)) return;
            try { prefixes.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!))); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
        }
    }

    private static bool HasDistribution(string packages, string name)
    {
        if (Directory.Exists(Path.Combine(packages, name))) return true;
        if (!Directory.Exists(packages)) return false;

        try { return Directory.EnumerateDirectories(packages, $"{name}-*.dist-info").Any(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private IEnumerable<string> FindExistingCondaExecutables(string userProfile)
    {
        var standardHomes = new[]
        {
            userProfile,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.GetPathRoot(_root)!,
        };
        var candidates = FindCondaExecutables()
            .Append(Environment.GetEnvironmentVariable("CONDA_EXE"))
            .Concat(PathEntries("conda.exe"))
            .Concat(PathEntries("conda.bat").Select(batch => ExecutableFromBase(Path.GetDirectoryName(Path.GetDirectoryName(batch)))))
            .Concat(standardHomes.SelectMany(home => new[] { "anaconda3", "miniforge3", "mambaforge" }
                .Select(name => ExecutableFromBase(Path.Combine(home, name)))));

        return candidates.Where(executable => IsLocalPath(executable) && File.Exists(executable))
            .Select(executable => Path.GetFullPath(executable!))
            .Where(executable => Directory.Exists(Path.Combine(BaseFromExecutable(executable), "Lib", "site-packages", "conda")))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<IReadOnlyList<string>> ListCondaEnvironmentsAsync(string executable, string scratch, string profile,
        string? config, Action<string> log, CancellationToken ct)
    {
        var start = CreateProcess(executable, ["--no-plugins", "env", "list", "--json"]);
        start.WorkingDirectory = scratch;
        start.Environment["PATH"] = CondaPath(BaseFromExecutable(executable), start.Environment["PATH"]);
        start.Environment["TEMP"] = start.Environment["TMP"] = scratch;
        start.Environment["USERPROFILE"] = profile;
        start.Environment["CONDA_OFFLINE"] = "true";
        start.Environment["CONDA_NO_PLUGINS"] = "true";
        start.Environment["CONDA_REPORT_ERRORS"] = "false";
        start.Environment["CONDA_REGISTER_ENVS"] = "false";
        start.Environment["CONDA_PKGS_DIRS"] = Path.Combine(scratch, "packages");
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.Environment["PYTHONNOUSERSITE"] = "1";
        start.Environment["PYTHONUTF8"] = "1";
        start.Environment.Remove("PYTHONHOME");
        start.Environment.Remove("PYTHONPATH");
        if (config is not null && !start.Environment.ContainsKey("CONDARC")) start.Environment["CONDARC"] = config;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var process = Process.Start(start);
            if (process is null) return [];
            using var cancellation = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            });
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token));
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode == 0)
            {
                using var json = JsonDocument.Parse(await output);
                if (json.RootElement.TryGetProperty("envs", out var paths) && paths.ValueKind == JsonValueKind.Array)
                    return paths.EnumerateArray().Where(path => path.ValueKind == JsonValueKind.String)
                        .Select(path => path.GetString()!).ToArray();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception error) when (error is Win32Exception or IOException or JsonException) { }

        log(T($"无法读取 {executable} 的环境列表，已检查其已知位置。", $"Could not read the environment list from {executable}. Its known locations were checked."));
        return [];
    }
}
