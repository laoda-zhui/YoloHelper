using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal sealed record TrainingRun(string Project, YoloTask Task, string Size, DateTimeOffset FinishedAt, string Device, string WeightPath, string OutputDirectory)
{
    public string Family { get; init; } = "YOLOv8";
    public int? CompletedEpochs { get; init; }

    [JsonIgnore]
    public string? ProjectDirectory { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, double>? BestCheckpointMetrics { get; init; }

    [JsonIgnore]
    public string Key => Path.GetFileName(OutputDirectory) + "-" + FinishedAt.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);
    [JsonIgnore] public ModelDetails? Details { get; init; }
    [JsonIgnore] public bool Best { get; init; }
    [JsonIgnore] public string ModelLabel => (Best ? T("最佳 · ", "Best · ") : "") + (Details?.Favorite == true ? "★ " : "") +
        Title;
    [JsonIgnore] public string Title => string.IsNullOrWhiteSpace(Details?.Name) ? Architecture : Details.Name;
    [JsonIgnore] public string FavoriteAction => Details?.Favorite == true ? T("取消收藏", "Remove favorite") : T("收藏模型", "Add favorite");
    [JsonIgnore] public string Architecture => Size == "custom" ? T("导入权重", "Imported weights") : $"{Family}{Size}";
    [JsonIgnore] public string ProjectInfo => ProjectDirectory is null
        ? TaskName(Task) : $"{TaskName(Task)} · {Path.GetFileName(ProjectDirectory)}";

    [JsonIgnore]
    public string DisplayName => $"{Project} · {TaskName(Task)} · {ModelLabel} · {FinishedAt.LocalDateTime:MM-dd HH:mm:ss}";

    public static string TaskName(YoloTask task) => task switch
    {
        YoloTask.Detect => T("矩形框检测", "Bounding box detection"),
        YoloTask.Segment => T("实例分割", "Instance segmentation"),
        YoloTask.Pose => T("关键点", "Keypoints"),
        YoloTask.Obb => T("旋转框", "Oriented boxes"),
        _ => throw new ArgumentOutOfRangeException(nameof(task))
    };
}

internal record DrawingOptions(string? Color, int Width, int Font, double Confidence)
{
    public string[] Arguments => ["--width", Width.ToString(CultureInfo.InvariantCulture),
        "--font", Font.ToString(CultureInfo.InvariantCulture), .. Color == null ? Array.Empty<string>() : new[] { "--color", Color }];
}

internal sealed record Prediction(byte[] Image, string Task, int Count, double? Milliseconds = null,
    Dictionary<string, byte[]>? Reports = null);
internal sealed record AutoAnnotationShape(string ClassName, double Score, double[][] Points, double[][] Keypoints, string[] KeypointNames);
internal sealed record AutoAnnotationResult(int Width, int Height, AutoAnnotationShape[] Shapes)
{
    public bool IsRegion { get; init; }
}
internal sealed record AutoAnnotationRegion(string Label, System.Windows.Rect Bounds);
internal sealed record AutoAnnotationStroke(string Label, IReadOnlyList<System.Windows.Point> Points);


internal static partial class YoloRunner
{
    private const string EventPrefix = "YOLO_STUDIO_EVENT ";
    private static readonly Regex TerminalCommands = new("\u001b\\[[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant);

    public static IReadOnlyList<TrainingRun> GetHistory(string root, IReadOnlyList<AnnotationProject>? projects = null,
        CancellationToken ct = default)
    {
        projects ??= new ProjectStore(root).LoadProjects(ct);
        var history = new List<TrainingRun>();
        var legacyDirectory = Path.Combine(root, "runs");
        ReadRuns(legacyDirectory, null);
        foreach (var project in projects)
            ReadRuns(Path.Combine(project.DirectoryPath, "runs"), project);
        return history.OrderByDescending(item => item.FinishedAt).ToArray();

        void ReadRuns(string directory, AnnotationProject? owner)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(directory)) return;
            foreach (var entry in Directory.EnumerateDirectories(directory))
            {
                ct.ThrowIfCancellationRequested();
                if (Path.GetFileName(entry).StartsWith(".deleting-training-run-", StringComparison.OrdinalIgnoreCase)) continue;
                var record = Path.Combine(entry, "history.json");
                if (!File.Exists(record)) continue;
                try
                {
                    var item = JsonSerializer.Deserialize<TrainingRun>(File.ReadAllText(record));
                    if (item is null || !Enum.IsDefined(item.Task)) continue;

                    var weight = Path.Combine(entry, "trained", "weights", "best.pt");
                    if (File.Exists(weight))
                        item = item with { WeightPath = weight, OutputDirectory = entry };
                    else if (owner is not null || !File.Exists(item.WeightPath))
                        continue;

                    string? projectDirectory = owner?.DirectoryPath;
                    if (owner is null)
                    {
                        var matching = projects.Where(project => project.Name == item.Project && project.Task == item.Task).Take(2).ToArray();
                        if (matching.Length == 1) projectDirectory = matching[0].DirectoryPath;
                    }
                    var project = owner ?? projects.FirstOrDefault(p => p.DirectoryPath == projectDirectory);
                    history.Add(item with { Project = owner?.Name ?? item.Project, ProjectDirectory = projectDirectory, Details = project?.ModelInfo.GetValueOrDefault(item.Key),
                        Best = project?.BestModel == item.Key });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    // A damaged or unreadable record does not prevent other runs from loading.
                }
            }
        }
    }

    public static string? DeleteTrainingRun(string root, IReadOnlyList<AnnotationProject> projects, TrainingRun run)
    {
        string runDirectory = Path.GetFullPath(run.OutputDirectory);
        var allowedParents = new[] { Path.Combine(Path.GetFullPath(root), "runs") }
            .Concat(projects.Select(project => Path.Combine(Path.GetFullPath(project.DirectoryPath), "runs")))
            .Select(Path.GetFullPath);
        string? parent = Directory.GetParent(runDirectory)?.FullName;
        if (parent is null || !allowedParents.Contains(parent, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(T(
                "这条训练记录不在 YoloHelper 管理的训练目录中，已取消删除。",
                "This training record is outside YoloHelper's managed run folders. Deletion was canceled."));

        var runInfo = new DirectoryInfo(runDirectory);
        if (!runInfo.Exists)
            throw new InvalidOperationException(T("训练目录不存在，已取消删除。", "The training folder is missing. Deletion was canceled."));
        for (string? path = runDirectory; path is not null; path = Path.GetDirectoryName(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(T(
                    "训练目录经过链接，已取消删除。",
                    "The training path contains a link. Deletion was canceled."));
        }

        string recordPath = Path.Combine(runDirectory, "history.json");
        if (!File.Exists(recordPath) || (File.GetAttributes(recordPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(T("找不到这次训练的历史记录，已取消删除。", "The run history file is missing. Deletion was canceled."));

        var recorded = JsonSerializer.Deserialize<TrainingRun>(File.ReadAllText(recordPath));
        if (recorded is null ||
            !string.Equals(Path.GetFullPath(recorded.OutputDirectory), runDirectory, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFullPath(recorded.WeightPath), Path.GetFullPath(run.WeightPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T(
                "训练记录与所选模型不匹配，已取消删除。请刷新历史模型后重试。",
                "The run record does not match the selected model. Deletion was canceled. Refresh model history and try again."));

        string weightPath = Path.GetFullPath(run.WeightPath);
        string relativeWeight = Path.GetRelativePath(runDirectory, weightPath);
        if (Path.IsPathRooted(relativeWeight) || relativeWeight == ".." ||
            relativeWeight.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !File.Exists(weightPath) ||
            (File.GetAttributes(weightPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(T(
                "所选权重不在这次训练的文件夹内，已取消删除。",
                "The selected weights are outside this training folder. Deletion was canceled."));

        string pending = Path.Combine(parent, $".deleting-training-run-{Guid.NewGuid():N}");
        Directory.Move(runDirectory, pending);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(pending, recursive: true);
                return null;
            }
            catch (DirectoryNotFoundException) when (!Directory.Exists(pending)) { return null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 0) continue;
                return T($"训练记录已从历史中移除，但仍有文件未能删除。请关闭占用文件的程序后清理以下目录。\n{pending}\n\n{error.Message}",
                    $"The training run was removed from history, but some files could not be deleted. Close any apps using them, then clean up this folder.\n{pending}\n\n{error.Message}");
            }
        }
    }

    // Older update helpers only accept the two Python scripts under Worker.
    public static async Task<TrainingRun> TrainAsync(EnvironmentStatus environment, string device, AnnotationProject project,
        TrainingConfig config, string? initial, string? resumeJob, Action<string> log, Action<int, int, double, TrainingMetrics?> progress, CancellationToken ct)
    {
        string size = config.Size;
        string? pretrained = null;
        if (resumeJob is null && initial is null)
        {
            var weights = new ModelWeights(environment.Root, config.Family, size, project.Task);
            pretrained = await weights.FindAsync(ct).ConfigureAwait(false)
                ?? throw new InvalidDataException(T("请先下载并校验所选模型。", "Download and verify the selected model first."));
            log(T($"已校验 {weights.Filename}", $"Verified {weights.Filename}"));
        }
        var job = resumeJob ?? Path.Combine(project.DirectoryPath, "runs", NewId());
        var yaml = Path.Combine(job, "dataset", "data.yaml");
        if (resumeJob is null)
        {
            var dataset = await Task.Run(() => DatasetExporter.ExportForTraining(project, Path.Combine(job, "dataset"), ct), ct).ConfigureAwait(false);
            log(T(
                $"训练集 {dataset.TrainCount} 张，验证集 {dataset.ValidationCount} 张，待标注 {dataset.PendingCount} 张。",
                $"Training images: {dataset.TrainCount}, validation images: {dataset.ValidationCount}, pending labels: {dataset.PendingCount}."));
            TrainingConfig.Save(job, config);
        }
        else if (!File.Exists(yaml) || File.Exists(Path.Combine(job, "history.json")))
            throw new InvalidOperationException(T("原训练数据集缺失或训练已完成。", "Original dataset missing or training already completed."));
        var output = Path.Combine(job, "trained");
        var arguments = new List<string>
        {
            "train", "--task", project.Task.ToString().ToLowerInvariant(), "--size", size,
            "--data", yaml,
            "--epochs", config.Epochs.ToString(CultureInfo.InvariantCulture), "--imgsz", config.ImageSize.ToString(CultureInfo.InvariantCulture),
            "--batch", config.Batch.ToString(CultureInfo.InvariantCulture), "--device", device, "--output", output
        };
        arguments.AddRange(["--optimizer", config.Optimizer, "--lr", config.LearningRate.ToString(CultureInfo.InvariantCulture),
            "--patience", config.Patience.ToString(CultureInfo.InvariantCulture)]);
        if (resumeJob is not null) arguments.Add("--resume");
        else if (initial is not null) arguments.AddRange(["--initial", initial]);
        else arguments.AddRange(["--pretrained", pretrained!]);
        if (config.Augmentation.Options is { } options)
            arguments.AddRange(["--augmentation", JsonSerializer.Serialize(options)]);
        if (project.Task == YoloTask.Pose && !project.KeypointNames.SequenceEqual(ProjectStore.CocoKeypointNames))
            arguments.Add("--custom-pose");

        var result = await RunAsync(environment, arguments, log,
            (done, total, seconds) => progress(done, total, seconds, TrainingMetrics.ReadLive(output)), Path.Combine(job, "train.log"), ct).ConfigureAwait(false);
        var weight = Path.Combine(output, "weights", "best.pt");
        if (!File.Exists(weight) || !string.Equals(weight, result.GetProperty("output").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("训练结果里没有可用的 best.pt。", "The training results contain no usable best.pt file."));
        if (config.Imported) size = "custom";
        var run = new TrainingRun(project.Name, project.Task, size, DateTimeOffset.Now, device, weight, job)
        {
            ProjectDirectory = project.DirectoryPath,
            Family = config.Imported ? "custom" : config.Family,
            CompletedEpochs = result.GetProperty("completed").GetInt32(),
            BestCheckpointMetrics = result.TryGetProperty("bestMetrics", out var metrics)
                ? metrics.Deserialize<Dictionary<string, double>>() : null
        };
        var record = Path.Combine(job, "history.json");
        File.WriteAllText(record + ".tmp", JsonSerializer.Serialize(run));
        File.Move(record + ".tmp", record);
        if (environment.IsManaged && !ct.IsCancellationRequested)
            new EnvironmentService(environment.Root).CleanInstallersAfterTraining(environment, log);
        return run;
    }

    internal static async Task<(byte[] Preview, string? SavedPath, int Processed, int Skipped, int Count)> PredictMediaAsync(
        EnvironmentStatus environment, string device, string model, string source, string? saveDirectory,
        DrawingOptions drawing, Action<int,int,double> progress, CancellationToken ct)
    {
        var id = "media-" + NewId();
        var job = Directory.CreateDirectory(Path.Combine(environment.Root, "temp", id)).FullName;
        var output = Path.Combine(saveDirectory ?? job, id);
        var pending = output + ".partial";
        try
        {
            var weights = Path.Combine(job, "model" + Path.GetExtension(model));
            await CopyAsync(model, weights, ct).ConfigureAwait(false);
            var packages = await new EnvironmentService(environment.Root).InferencePackagesAsync(environment, model, ct);
            Directory.CreateDirectory(pending);
            var result = await RunAsync(environment, ["media", "--model", weights, "--device", device, "--image", source,
                "--output", pending, .. (saveDirectory == null ? Array.Empty<string>() : new[] { "--save" }), "--confidence", drawing.Confidence.ToString(CultureInfo.InvariantCulture), .. drawing.Arguments],
                _ => { }, progress, null, ct, packagesDirectory: packages, predictionDirectory: job).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var preview = await File.ReadAllBytesAsync(Path.Combine(pending, "preview.png"), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (saveDirectory != null) Directory.Move(pending, output);
            return (preview, saveDirectory == null ? null : output, result.GetProperty("processed").GetInt32(),
                result.GetProperty("skipped").GetInt32(), result.GetProperty("count").GetInt32());
        }
        finally
        {
            foreach (var path in new[] { job, pending })
                try { if (Directory.Exists(path)) Directory.Delete(path, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal sealed class ImageSession : IDisposable
    {
        private readonly CancellationTokenSource lifetime = new();
        private readonly EnvironmentStatus environment;
        private readonly string model, device, job;
        private readonly DateTime modified;
        private readonly Task<PythonSession> ready;
        private long requestNumber;

        internal ImageSession(EnvironmentStatus environment, string model, string device)
        {
            this.environment = environment;
            this.model = model;
            this.device = device;
            modified = File.GetLastWriteTimeUtc(model);
            job = Path.Combine(environment.Root, "temp", "image-" + NewId());
            ready = Task.Run(() => LoadAsync(lifetime.Token));
        }

        internal bool Matches(EnvironmentStatus env, string path, string target) =>
            environment == env && model == path && device == target && File.GetLastWriteTimeUtc(path) == modified &&
            !ready.IsCanceled && !ready.IsFaulted && (!ready.IsCompletedSuccessfully || ready.Result.Alive);

        internal bool Loaded => ready.IsCompletedSuccessfully;

        private async Task<PythonSession> LoadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(job);
            var weights = Path.Combine(job, "model" + Path.GetExtension(model));
            await CopyAsync(model, weights, ct).ConfigureAwait(false);
            var packages = await new EnvironmentService(environment.Root).InferencePackagesAsync(environment, model, ct);
            ct.ThrowIfCancellationRequested();
            var worker = new PythonSession(environment, packages, ["image-session", "--model", weights, "--device", device], job);
            try
            {
                await worker.ExchangeAsync(null, _ => { }, null, ct).ConfigureAwait(false);
                return worker;
            }
            catch { worker.Dispose(); throw; }
        }

        internal async Task<Prediction> PredictAsync(string image, DrawingOptions drawing, CancellationToken ct)
        {
            var worker = await ready.WaitAsync(ct).ConfigureAwait(false);
            // The session already has a unique folder. Repeating its long ID
            // in child paths can exceed MAX_PATH in Python on Windows 10.
            var directory = Path.Combine(job, Interlocked.Increment(ref requestNumber).ToString(CultureInfo.InvariantCulture));
            var output = Path.Combine(directory, "preview.png");
            Directory.CreateDirectory(directory);
            try
            {
                var source = image;
                if (image.Length >= 260)
                {
                    source = Path.Combine(directory, "source" + Path.GetExtension(image));
                    await CopyAsync(image, source, ct).ConfigureAwait(false);
                }
                var result = await worker.ExchangeAsync(["predict", "--model", model, "--device", device,
                    "--image", source, "--output", output, "--report=" + Path.GetFileName(image),
                    "--confidence", drawing.Confidence.ToString(CultureInfo.InvariantCulture), .. drawing.Arguments],
                    _ => { }, null, ct).ConfigureAwait(false);
                var reports = new Dictionary<string, byte[]>();
                foreach (var file in Directory.EnumerateFiles(directory, "results.*"))
                    reports.Add(Path.GetFileName(file), await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false));
                return new Prediction(await File.ReadAllBytesAsync(output, ct).ConfigureAwait(false),
                    result.GetProperty("task").GetString()!, result.GetProperty("count").GetInt32(), Reports: reports);
            }
            finally { Clean(directory); }
        }

        private static void Clean(string path)
        {
            try { Directory.Delete(path, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            lifetime.Cancel();
            _ = ready.ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully) task.Result.Dispose();
                else _ = task.Exception;
                lifetime.Dispose();
                Clean(job);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    public static async Task<Prediction> PredictAsync(EnvironmentStatus environment, string device, string model,
        string image, Action<string> log, CancellationToken ct, bool benchmark = false)
    {
        var job = Path.Combine(environment.Root, "temp", "predict-" + NewId());
        Directory.CreateDirectory(job);
        try
        {
            var modelCopy = Path.Combine(job, "model" + Path.GetExtension(model));
            var imageCopy = Path.Combine(job, "source.png");
            await CopyAsync(model, modelCopy, ct).ConfigureAwait(false);
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                using var source = File.OpenRead(image);
                ProjectImageFile.WritePng(ProjectImageFile.Decode(source), imageCopy);
            }, ct).ConfigureAwait(false);
            var packages = await new EnvironmentService(environment.Root).InferencePackagesAsync(environment, model, ct);
            var output = Path.Combine(job, "preview.png");
            var result = await RunAsync(environment, ["predict", "--model", modelCopy, "--image", imageCopy, "--device", device,
                "--output", output, .. (benchmark ? new[] { "--benchmark" } : Array.Empty<string>())], log, null, null, ct, packagesDirectory: packages, predictionDirectory: job).ConfigureAwait(false);
            if (!File.Exists(output)) throw new InvalidOperationException(T("识别结束后未找到结果图。", "Prediction finished without producing a result image."));
            return new Prediction(await File.ReadAllBytesAsync(output, ct).ConfigureAwait(false), result.GetProperty("task").GetString()!, result.GetProperty("count").GetInt32(),
                benchmark ? result.GetProperty("milliseconds").GetDouble() : null);
        }
        finally
        {
            try { Directory.Delete(job, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task<PreparedGestureModel> PrepareGestureModelAsync(EnvironmentStatus environment,
        Action<string> log, Action<int?> progress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            progress(null);
            log(T("正在检查自动标注组件…", "Checking auto-labeling components…"));
            var packages = await new EnvironmentService(environment.Root).PrepareAutoAnnotationAsync(environment, log, timeout.Token)
                .ConfigureAwait(false);
            log(T("标注组件已就绪，正在准备 EfficientSAM 模型…", "Components are ready. Preparing the EfficientSAM model…"));
            var session = new PreparedGestureModel(environment, packages);
            try
            {
                await session.SendAsync(null, log, progress, timeout.Token).ConfigureAwait(false);
                return session;
            }
            catch { session.Dispose(); throw; }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(T("自动标注模型准备超时。请查看日志并重试。", "Model preparation timed out. Check the log and try again."));
        }
    }

    public static async Task<AutoAnnotationResult> AnnotateAsync(EnvironmentStatus environment, string device, YoloTask task,
        string image, string? model, string? prompt, double confidence, Action<string> log, CancellationToken ct,
        AutoAnnotationRegion? region = null, AutoAnnotationStroke? stroke = null, PreparedGestureModel? preparedGesture = null)
    {
        var job = Path.Combine(environment.Root, "temp", "annotate-" + NewId());
        Directory.CreateDirectory(job);
        try
        {
            var output = Path.Combine(job, "annotations.json");
            var arguments = new List<string>
            {
                "annotate", "--task", task.ToString().ToLowerInvariant(), "--image", image, "--output", output,
                "--confidence", confidence.ToString(CultureInfo.InvariantCulture), "--device", device
            };
            string? packagesDirectory = null;
            if (model is null && prompt is not null)
                packagesDirectory = await new EnvironmentService(environment.Root).PrepareAutoAnnotationAsync(environment, log, ct)
                    .ConfigureAwait(false);
            else if (model is null && (region is not null || stroke is not null))
            {
                if (preparedGesture?.Environment != environment)
                    throw new InvalidOperationException(T("请先在「自动标注」窗口点击「加载模型」。", "Select Load model in the Auto-label dialog first."));

                arguments.Add("--offline-model");
            }
            if (model is not null)
            {
                var modelCopy = Path.Combine(job, "model.pt");
                await CopyAsync(model, modelCopy, ct).ConfigureAwait(false);
                arguments.AddRange(["--model", modelCopy]);
            }
            else if (prompt is not null)
            {
                arguments.AddRange(["--prompt", prompt]);
            }
            else if (region is not null)
            {
                var bounds = region.Bounds;
                arguments.Add("--box");
                arguments.AddRange(new[] { bounds.Left, bounds.Top, bounds.Right, bounds.Bottom }.Select(value => value.ToString(CultureInfo.InvariantCulture)));
                arguments.AddRange(["--label", region.Label]);
            }
            else if (stroke is not null)
            {
                var strokeFile = Path.Combine(job, "stroke.json");
                await File.WriteAllTextAsync(strokeFile, JsonSerializer.Serialize(stroke.Points.Select(point => new[] { point.X, point.Y })), ct)
                    .ConfigureAwait(false);
                arguments.AddRange(["--stroke", strokeFile, $"--label={stroke.Label}"]);
            }
            else throw new ArgumentException(T("请选择自动标注方式。", "Choose an auto-labeling method."));

            if (region != null || stroke != null)
                await preparedGesture!.SendAsync(arguments, log, null, ct).ConfigureAwait(false);
            else
                await RunAsync(environment, arguments, log, null, null, ct, packagesDirectory).ConfigureAwait(false);
            if (!File.Exists(output)) throw new InvalidOperationException(T(
                "自动标注结束后未找到候选结果。",
                "Auto-labeling finished without producing candidate annotations."));
            await using var file = File.OpenRead(output);
            var annotations = await JsonSerializer.DeserializeAsync<AutoAnnotationResult>(file,
                new JsonSerializerOptions(JsonSerializerDefaults.Web), ct).ConfigureAwait(false);
            return annotations is { Width: > 0, Height: > 0, Shapes: not null }
                ? annotations with { IsRegion = region is not null || stroke is not null } : throw new InvalidOperationException(T(
                    "自动标注结果格式无效。",
                    "The auto-labeling result has an invalid format."));
        }
        finally
        {
            try { Directory.Delete(job, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        await using var input = File.OpenRead(source);
        await using var output = File.Create(destination);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
    }

    private static async Task<JsonElement> RunAsync(EnvironmentStatus environment, IReadOnlyList<string> arguments,
        Action<string> log, Action<int, int, double>? progress, string? logPath, CancellationToken ct, string? packagesDirectory = null,
        Action<int?>? downloadProgress = null, string? predictionDirectory = null)
    {
        ct.ThrowIfCancellationRequested();
        var script = Path.Combine(AppContext.BaseDirectory, "Worker", "runner.py");
        var start = EnvironmentService.CreatePythonStartInfo(environment, ["-u", script, .. arguments]);
        if (predictionDirectory is not null) start.Environment["YOLO_CONFIG_DIR"] = Path.Combine(predictionDirectory, "ultralytics-settings");
        if (packagesDirectory is not null) start.Environment["PYTHONPATH"] = packagesDirectory;
        bool trackStartup = arguments[0] is "train" or "classes";
        if (trackStartup)
        {
            start.Environment["YOLOHELPER_REPORT_STAGE"] = "1";
            start.Environment["YOLO_OFFLINE"] = "true";
        }
        using var file = logPath is null ? null : new StreamWriter(logPath, append: true) { AutoFlush = true };
        using var synchronizedLog = file is null ? null : TextWriter.Synchronized(file);
        bool allowRetry = trackStartup && !arguments.Contains("--resume");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var result = await RunAttemptAsync(start, log, progress, downloadProgress, synchronizedLog, trackStartup,
                allowRetry, ct).ConfigureAwait(false);
            if (result.HasValue) return result.Value;
            allowRetry = false;
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
    }

    // A null result requests one retry before any model or training work has begun.
    private static async Task<JsonElement?> RunAttemptAsync(ProcessStartInfo start, Action<string> log,
        Action<int, int, double>? progress, Action<int?>? downloadProgress, TextWriter? synchronizedLog,
        bool trackStartup, bool allowRetry, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new InvalidOperationException(T("未能启动 YOLO 运行进程。", "Could not start the YOLO worker."));
        using var cancellation = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        string? stage = null;
        JsonElement? result = null;
        var errors = new Queue<string>();

        async Task ReadAsync(StreamReader stream, bool standardError)
        {
            while (await stream.ReadLineAsync().ConfigureAwait(false) is { } rawLine)
            {
                var line = TerminalCommands.Replace(rawLine, "");
                if (line.Length == 0) continue;
                synchronizedLog?.WriteLine(line);
                if (!standardError && line.StartsWith(EventPrefix, StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(line.AsMemory(EventPrefix.Length));
                    var message = document.RootElement;
                    var kind = message.GetProperty("kind").GetString();
                    if (kind == "stage")
                    {
                        stage = message.GetProperty("stage").GetString();
                        allowRetry &= stage is "torch" or "dependencies";
                        continue;
                    }
                    allowRetry = false;
                    switch (kind)
                    {
                        case "complete": result = message.Clone(); break;
                        case "epoch":
                            progress?.Invoke(message.GetProperty("done").GetInt32(), message.GetProperty("total").GetInt32(),
                                message.TryGetProperty("seconds", out var duration) && duration.TryGetDouble(out double seconds) ? seconds : 0);
                            break;
                        case "progress" when downloadProgress is not null:
                            downloadProgress(message.TryGetProperty("percent", out var value) && value.ValueKind == JsonValueKind.Number
                                && value.TryGetInt32(out int percent) && percent is >= 0 and <= 100 ? percent : null);
                            break;
                        case "state": log(message.GetProperty("message").GetString()!); break;
                    }
                    continue;
                }
                if (standardError)
                {
                    errors.Enqueue(line);
                    if (errors.Count > 5) errors.Dequeue();
                }
                else allowRetry = false;
                log(line);
            }
        }

        await Task.WhenAll(ReadAsync(process.StandardOutput, false), ReadAsync(process.StandardError, true),
            process.WaitForExitAsync()).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode == 0 && result.HasValue) return result.Value;

        var detail = string.Join(Environment.NewLine, errors);
        var summary = WorkerExitMessage(process.ExitCode, trackStartup ? stage ?? "python" : null);
        synchronizedLog?.WriteLine($"[YoloHelper] PID {process.Id} · {timer.ElapsedMilliseconds} ms · {summary}");
        if (allowRetry && process.ExitCode == 5 && errors.Count == 0)
        {
            var retry = T("正在重新启动 YOLO 进程（仅重试一次）…", "Restarting the YOLO worker once…");
            synchronizedLog?.WriteLine(retry);
            log(summary + " " + retry);
            return null;
        }
        if (detail.Length > 0) throw new InvalidOperationException(detail);
        if (trackStartup && stage is null && process.ExitCode == 5)
        {
            var advice = T("Python 尚未响应。请保存工作并完全退出 YoloHelper，从开始菜单或安装目录重新打开。若仍失败，请检查启动环境是否限制子进程，并运行「环境检测」。",
                "Python did not respond. Save your work, exit YoloHelper completely, then reopen it from Start or its installation folder. If this persists, check for restrictions on child processes and run Check environment.");
            synchronizedLog?.WriteLine(advice);
            throw new InvalidOperationException(summary + " " + advice);
        }
        throw new InvalidOperationException(summary + T(" 请在「环境部署」中运行「环境检测」。",
            " Run Check environment in Environment setup."));
    }

    private static string WorkerExitMessage(int code, string? stage = null)
    {
        string phase = stage switch
        {
            "python" => T("等待 Python 首次响应", "waiting for Python to respond"),
            "torch" => T("加载 PyTorch", "loading PyTorch"),
            "dependencies" => T("加载 Ultralytics 等依赖", "loading Ultralytics and other dependencies"),
            "prepare" => T("准备任务", "preparing the task"),
            "weights" => T("读取权重", "reading weights"),
            "train" => T("训练", "training"),
            _ => ""
        };
        string exitCode = code < 0 ? $"0x{code:X8}" : code.ToString(CultureInfo.InvariantCulture);
        string status = code == 0 ? T("YOLO 进程未返回结果。", "The YOLO worker returned no result.") :
            T($"YOLO 进程已退出，退出码 {exitCode}。", $"The YOLO worker exited with code {exitCode}.");
        return phase.Length == 0 ? status : status + T($"最后阶段：{phase}。", $" Last stage: {phase}.");
    }

    private static string NewId() => $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
}
