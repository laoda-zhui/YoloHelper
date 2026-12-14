using System.Globalization;
using System.Text.Json;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal static partial class YoloRunner
{
    internal static async Task<Dictionary<ProjectImage, AutoAnnotationResult>> BatchAsync(EnvironmentStatus env,
        string device, AnnotationProject project, ProjectImage[] images, string model, double confidence,
        IProgress<string> progress, CancellationToken ct)
    {
        var job = Directory.CreateDirectory(Path.Combine(env.Root, "temp", "labels-" + NewId())).FullName;
        try
        {
            var manifest = Path.Combine(job, "images.json");
            await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(images.Select(project.GetImagePath)), ct);
            await RunAsync(env, ["batch-labels", "--task", project.Task.ToString().ToLowerInvariant(), "--device", device,
                "--model", model, "--manifest", manifest, "--folder", job, "--confidence", confidence.ToString(CultureInfo.InvariantCulture)],
                _ => { }, (i, n, _) => progress.Report(T($"预标注 {i} / {n}", $"Pre-labeling {i} / {n}")), null, ct, predictionDirectory: job).ConfigureAwait(false);
            var result = new Dictionary<ProjectImage, AutoAnnotationResult>();
            for (int i = 0; i < images.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(job, $"{i}.json");
                if (!File.Exists(path)) continue;
                var item = JsonSerializer.Deserialize<AutoAnnotationResult>(await File.ReadAllTextAsync(path, ct), JsonSerializerOptions.Web);
                if (item is { Shapes.Length: > 0 } && item.Width == images[i].Width && item.Height == images[i].Height)
                    result[images[i]] = item;
            }
            return result;
        }
        finally { CleanLabelJob(job); }
    }

    internal static async Task<ImportResult> VideoAsync(EnvironmentStatus env, AnnotationProject project, string video,
        double interval, bool seconds, int limit, IProgress<string> progress, CancellationToken ct)
    {
        var job = Directory.CreateDirectory(Path.Combine(env.Root, "temp", "frames-" + NewId())).FullName;
        try
        {
            var args = new List<string> { "frames", "--video", video, "--folder", job,
                "--interval", interval.ToString(CultureInfo.InvariantCulture), "--limit", limit.ToString(CultureInfo.InvariantCulture) };
            if (seconds) args.Add("--seconds");
            await RunAsync(env, args, _ => { }, (i, n, _) => progress.Report(T($"已抽取 {i} 张 · 上限 {n}", $"Extracted {i} · limit {n}")),
                null, ct, predictionDirectory: job).ConfigureAwait(false);
            var files = Directory.GetFiles(job, "frame-*.png").Order().ToArray();
            var copy = project.SnapshotForDatasetImport();
            IEnumerable<string> Inputs()
            {
                for (int i = 0; i < files.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress.Report(T($"导入 {i+1} / {files.Length}", $"Importing {i+1} / {files.Length}"));
                    yield return files[i];
                }
            }
            var created = new List<string>();
            try
            {
                return await Task.Run(() => copy.ImportFiles(Inputs(), onCreated: created.Add), ct).ConfigureAwait(false);
            }
            catch
            {
                foreach (string file in created)
                {
                    try { File.Delete(file); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                throw;
            }
        }
        finally { CleanLabelJob(job); }
    }

    private static void CleanLabelJob(string job)
    {
        try { Directory.Delete(job, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
