namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    internal async Task<string?> InferencePackagesAsync(EnvironmentStatus status, string model, CancellationToken ct)
    {
        if (!Path.GetExtension(model).Equals(".onnx", StringComparison.OrdinalIgnoreCase)) return null;
        async Task<bool> Available(string? path)
        {
            var probe = CreatePythonStartInfo(status, ["-c", "import onnxruntime as ort; assert 'CPUExecutionProvider' in ort.get_available_providers()"]);
            if (path != null) probe.Environment["PYTHONPATH"] = path;
            return await RunAsync(probe, _ => { }, ct).ConfigureAwait(false) == 0;
        }
        if (await Available(null)) return null;
        var interpreter = Path.GetFullPath(status.PythonExecutable).ToUpperInvariant();
        var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{interpreter}|{File.GetLastWriteTimeUtc(interpreter).Ticks}|{OnnxRuntimeVersion}")));
        var target = Path.Combine(_root, "onnx-runtime", key);
        if (Directory.Exists(target) && await Available(target)) return target;
        var staging = Directory.CreateDirectory(target + "-" + Guid.NewGuid().ToString("N")).FullName;
        try
        {
            if (await InstallPipAsync(status, ["--target", staging, "--only-binary=:all:", "--no-deps",
                    $"onnxruntime=={OnnxRuntimeVersion}", "flatbuffers", "coloredlogs", "humanfriendly", "protobuf"],
                    _ => { }, ct).ConfigureAwait(false) != 0 || !await Available(staging))
                throw new InvalidOperationException(T("ONNX Runtime 安装失败，请检查网络或在当前环境安装 onnxruntime。",
                    "Could not install ONNX Runtime. Check your network or install onnxruntime in the selected environment."));
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(target) && await Available(target)) return target;
            if (Directory.Exists(target)) Directory.Move(target, staging + ".old");
            Directory.Move(staging, target);
            return target;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private const string OnnxExportVersion = "1.23.2";

    private static Task<int> CheckOnnxExportAsync(EnvironmentStatus status, Action<string> log, CancellationToken ct)
    {
        const string probe = """
            import sys
            import onnx
            from packaging.version import Version

            compatible = Version("1.12.0") <= Version(onnx.__version__) < Version("2") and onnx.defs.onnx_opset_version() >= 17
            sys.exit(0 if compatible else 1)
            """;
        return RunAsync(CreatePythonStartInfo(status, ["-c", probe]), log, ct);
    }

    internal async Task PrepareOnnxExportAsync(EnvironmentStatus status, Action<string> log, CancellationToken ct)
    {
        if (!status.IsManaged)
        {
            if (await CheckOnnxExportAsync(status, log, ct).ConfigureAwait(false) == 0) return;
            throw new InvalidOperationException(T(
                $"已有环境缺少兼容的 ONNX 组件。请在该环境中运行 python -m pip install onnx=={OnnxExportVersion}，也可切换到 YoloHelper 部署的环境。",
                $"The existing environment needs a compatible ONNX package. Run python -m pip install onnx=={OnnxExportVersion} in that environment, or select a YoloHelper-managed environment."));
        }

        if (!string.Equals(status.Prefix, _prefix, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(status.PythonExecutable, Path.Combine(_prefix, "python.exe"), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(OwnerMarker(_prefix)) || !File.Exists(status.PythonExecutable))
        {
            throw new InvalidOperationException(T(
                "请先完成环境部署，再导出 ONNX。",
                "Set up the YOLO environment before exporting ONNX."));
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

        if (await CheckOnnxExportAsync(status, log, ct).ConfigureAwait(false) == 0) return;
        log(T("正在安装 ONNX 导出组件。首次安装需要联网。", "Installing the ONNX export dependency. Installation requires internet access."));
        if (await InstallPipAsync(status, [$"onnx=={OnnxExportVersion}"], log, ct).ConfigureAwait(false) != 0 ||
            await CheckOnnxExportAsync(status, log, ct).ConfigureAwait(false) != 0)
        {
            throw new InvalidOperationException(T(
                "ONNX 导出组件安装失败。请查看日志并重试。",
                "Could not install the ONNX export dependency. Check the log and try again."));
        }
    }
}
