namespace YoloStudio.Services;

internal static partial class YoloRunner
{
    public static async Task ExportOnnxAsync(EnvironmentStatus environment, string model, string output, Action<string> log, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Path.GetExtension(model).Equals(".pt", StringComparison.OrdinalIgnoreCase) || !File.Exists(model))
            throw new ArgumentException(T("请选择存在的 Ultralytics .pt 权重。", "Select an existing Ultralytics .pt weights file."));
        if (!Path.GetExtension(output).Equals(".onnx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(T("请选择以 .onnx 结尾的保存路径。", "Choose a destination ending in .onnx."));

        string destination = Path.GetFullPath(output);
        string outputDirectory = Path.GetDirectoryName(destination)!;
        string job = Path.GetFullPath(Path.Combine(environment.Root, "temp", "onnx-" + NewId()));
        string pending = Path.Combine(outputDirectory, $".yolohelper-{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(job);
        try
        {
            string modelCopy = Path.Combine(job, "model.pt");
            string stagedOutput = Path.Combine(job, "export.onnx");
            await CopyAsync(model, modelCopy, ct).ConfigureAwait(false);
            await new EnvironmentService(environment.Root).PrepareOnnxExportAsync(environment, log, ct).ConfigureAwait(false);
            var result = await RunAsync(environment, ["export-onnx", "--model", modelCopy, "--output", stagedOutput],
                log, null, null, ct).ConfigureAwait(false);
            var file = new FileInfo(stagedOutput);
            if (!string.Equals(stagedOutput, result.GetProperty("output").GetString(), StringComparison.OrdinalIgnoreCase)
                || !file.Exists || file.Length == 0)
                throw new InvalidOperationException(T("导出结束后未找到有效的 ONNX 文件。", "The export did not produce a valid ONNX file."));

            // A temporary file beside the destination lets the final rename stay on its volume.
            await CopyAsync(stagedOutput, pending, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            try { Directory.Delete(job, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
