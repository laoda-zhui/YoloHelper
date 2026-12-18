using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal sealed record ModelWeights(string Root, string Family, string Size, YoloTask TaskType)
{
    internal static readonly string[] Families = ["YOLOv8", "YOLO11", "YOLO26"];
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(35) };
    private static readonly Lazy<Dictionary<string,string>> Digests = new(() =>
        JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "YoloHelper.weights.json"))) ?? throw new InvalidDataException());

    internal static string Expected(string name) => Digests.Value[name];

    internal string Filename
    {
        get
        {
            if (!Families.Contains(Family) || Size is not ("n" or "s" or "m" or "l" or "x") ||
                (TaskType != YoloTask.Detect && Family != "YOLOv8"))
                throw new InvalidDataException(T("不支持该模型与任务组合。", "Unsupported model and task combination."));
            var suffix = TaskType switch { YoloTask.Detect => "", YoloTask.Segment => "-seg",
                YoloTask.Pose => "-pose", YoloTask.Obb => "-obb", _ => throw new InvalidDataException() };
            return $"{Family.ToLowerInvariant()}{Size}{suffix}.pt";
        }
    }
    private string Local => Path.Combine(Root, "weights", Filename);
    private string Alternate => Path.Combine(Root, "weights", "v8.4.0", Filename);
    internal bool Cached => File.Exists(Local) || File.Exists(Alternate);
    internal string Target => File.Exists(Local) ? Alternate : Local;

    private async Task<bool> ValidAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return false;
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false))
            .Equals(Digests.Value[Filename], StringComparison.OrdinalIgnoreCase);
    }

    internal async Task<string?> FindAsync(CancellationToken ct)
    {
        if (await ValidAsync(Local, ct).ConfigureAwait(false)) return Local;
        return await ValidAsync(Alternate, ct).ConfigureAwait(false) ? Alternate : null;
    }

    internal async Task<string> InstallAsync(Action<string> log, IProgress<int?> progress, CancellationToken ct,
        HttpClient? client = null)
    {
        ct.ThrowIfCancellationRequested();
        if (await FindAsync(ct).ConfigureAwait(false) is { } ready) return ready;
        var target = Target;
        if (File.Exists(target)) throw new IOException(T($"请先移走校验失败的文件 {target}", $"Move the invalid file before retrying · {target}"));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + "." + Guid.NewGuid().ToString("N") + ".part";
        var official = $"https://github.com/ultralytics/assets/releases/download/v8.4.0/{Filename}";
        foreach (var url in new[] { official, "https://gh-proxy.org/" + official })
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                log($"{Filename} · {new Uri(url).Host}");
                progress.Report(null);
                using var response = await (client ?? Client).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0, received = 0;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[131072];
                    int last = -1;
                    while (true)
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        int count = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                        if (count == 0) break;
                        received += count;
                        if (received > 256L * 1024 * 1024) throw new InvalidDataException("256 MiB limit");
                        await output.WriteAsync(buffer.AsMemory(0,count), ct).ConfigureAwait(false);
                        int percent = total > 0 ? (int)Math.Min(99, received * 100 / total) : (int)(received >> 20);
                        if (percent == last) continue;
                        last = percent;
                        progress.Report(total > 0 ? percent : null);
                        if (percent % 10 == 0) log($"{Filename} · {received / 1048576d:F1} MiB");
                    }
                }
                if (!await ValidAsync(part, ct).ConfigureAwait(false))
                    throw new InvalidDataException(T("权重 SHA-256 校验失败", "Weight SHA-256 mismatch"));
                ct.ThrowIfCancellationRequested();
                File.Move(part, target);
                progress.Report(100);
                return target;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                log(e is OperationCanceledException ? T("下载超时，尝试备用来源。", "Download timed out. Trying fallback.") : e.Message);
            }
            finally { File.Delete(part); }
        }
        throw new IOException(T($"无法下载或校验 {Filename}。请重试或手动保存到 {target}。\n{official}",
            $"Could not download or verify {Filename}. Retry or save to {target}.\n{official}"));
    }
}
