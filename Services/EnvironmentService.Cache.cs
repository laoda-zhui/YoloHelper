using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    // Keep this separate from user settings. A damaged cache must never reset a workspace.
    private static readonly string CacheFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YoloHelper", "environment-check.json");

    private sealed record Snapshot(DateTimeOffset CheckedUtc, string Fingerprint, string Device,
        string Description, bool CudaFallback, bool CudaAvailable, string? DriverAdvice, ModelChecks Checks);

    private string Fingerprint(EnvironmentStatus status, string? selection)
    {
        var data = new StringBuilder();
        void Add(string? value) => data.Append(value).Append('\0');
        void Stamp(string path)
        {
            var item = new FileInfo(path);
            Add(item.Exists ? $"{item.Length}/{item.LastWriteTimeUtc.Ticks}" : "-");
        }

        Add(UpdateService.CurrentVersion.ToString());
        Add(IsChinese ? "zh" : "en");
        Add(_root);
        Add(selection);
        Add(status.PythonExecutable);
        Add(status.Prefix);
        Add(status.IsManaged.ToString());
        Add(Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES"));
        Add(Environment.GetEnvironmentVariable("CUDA_DEVICE_ORDER"));
        Stamp(Path.Combine(Environment.SystemDirectory, "nvcuda.dll"));
        Stamp(Path.Combine(Environment.SystemDirectory, "nvml.dll"));
        Stamp(status.PythonExecutable);
        Stamp(Path.Combine(status.Prefix, "pyvenv.cfg"));
        Stamp(Path.Combine(status.Prefix, "conda-meta", "history"));
        string packages = Path.Combine(status.Prefix, "Lib", "site-packages");
        Add(Directory.GetLastWriteTimeUtc(packages).Ticks.ToString());
        foreach (string file in new[] {
            "torch/__init__.py", "torch/version.py", "torch/lib/torch_cpu.dll", "torch/lib/torch_cuda.dll",
            "torchvision/__init__.py", "torchvision/version.py", "torchvision/_C.pyd",
            "ultralytics/__init__.py", "ultralytics/nn/tasks.py", "ultralytics/utils/loss.py",
            "ultralytics/cfg/models/v8/yolov8.yaml", "ultralytics/cfg/models/11/yolo11.yaml",
            "ultralytics/cfg/models/26/yolo26.yaml" })
            Stamp(Path.Combine(packages, file));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToString())));
    }

    private static bool Passed(ModelChecks? checks, string device) =>
        checks?.Cpu != null && !checks.Failed("cpu") &&
        (device == "cpu" ? checks.Gpu == null : int.TryParse(device, out int index) &&
            index >= 0 && device == index.ToString() && !checks.Failed(device));

    internal (EnvironmentStatus Status, bool CudaAvailable, DateTimeOffset CheckedUtc)? RestoreCheck(string? selection)
    {
        try
        {
            if (!File.Exists(CacheFile) || new FileInfo(CacheFile).Length > 32768) return null;
            var saved = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(CacheFile));
            if (saved == null || string.IsNullOrWhiteSpace(saved.Description) || !Passed(saved.Checks, saved.Device)) return null;
            var age = DateTimeOffset.UtcNow - saved.CheckedUtc;
            if (age < TimeSpan.Zero || age >= TimeSpan.FromDays(7)) return null;

            // Resolve the interpreter from the current selection, never from the cache.
            EnvironmentStatus status;
            if (!string.IsNullOrWhiteSpace(selection))
                status = ExistingInterpreter(ResolvePython(selection));
            else if (File.Exists(OwnerMarker(_prefix)))
                status = new EnvironmentStatus(_root, "", _prefix, "cpu", "");
            else
            {
                var python = LocalCondaPrefixes().Select(p => Path.Combine(p, "python.exe")).FirstOrDefault(File.Exists);
                if (python == null) return null;
                status = ExistingInterpreter(python);
            }
            if (!File.Exists(status.PythonExecutable) || saved.Fingerprint != Fingerprint(status, selection)) return null;
            return (status with { Device = saved.Device, Description = saved.Description, Checks = saved.Checks,
                CudaFallback = saved.CudaFallback, DriverAdvice = saved.DriverAdvice }, saved.CudaAvailable, saved.CheckedUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                                  InvalidOperationException or ArgumentException or NotSupportedException) { return null; }
    }

    internal void SaveCheck(EnvironmentStatus? status, string? selection, bool cudaAvailable, DateTimeOffset checkedUtc)
    {
        string temporary = CacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (status == null || !Passed(status.Checks, status.Device))
            {
                File.Delete(CacheFile);
                return;
            }
            var snapshot = new Snapshot(checkedUtc, Fingerprint(status, selection), status.Device, status.Description,
                status.CudaFallback, cudaAvailable, status.DriverAdvice, status.Checks!);
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot));
            File.Move(temporary, CacheFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            System.Diagnostics.Trace.TraceWarning("Environment cache: {0}", e.Message);
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
