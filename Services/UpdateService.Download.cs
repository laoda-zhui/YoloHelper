using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace YoloStudio.Services;

internal static partial class UpdateService
{
    private static async Task<UpdateSource> DownloadAsync(HttpClient http, UpdateRelease release, string name, long size,
        string hash, IReadOnlyList<string> parts, string bundle, UpdateDownloadKind kind,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        if (size is <= 0 or > MaxDownload || parts.Count != (size + PartSize - 1) / PartSize) throw InvalidFeed();
        var source = release.Source;
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new(kind, 0, source));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            try
            {
                await using var output = new FileStream(bundle, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    128 * 1024, FileOptions.Asynchronous);
                if (source == UpdateSource.EdgeOne)
                    await DownloadPartsAsync(http, release.Version, name, size, parts, output, kind, progress, timeout.Token)
                        .ConfigureAwait(false);
                else
                    await DownloadGitHubAsync(http, AssetUrl(release.Version, name), size, output, kind, progress, timeout.Token)
                        .ConfigureAwait(false);
                await output.FlushAsync(timeout.Token).ConfigureAwait(false);
                output.Position = 0;
                var actual = await SHA256.HashDataAsync(output, timeout.Token).ConfigureAwait(false);
                if (output.Length != size || !Convert.ToHexString(actual).Equals(hash, StringComparison.OrdinalIgnoreCase))
                    throw BadDownload();
                progress?.Report(new(kind, 100, source));
                return source;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && attempt == 0 &&
                (error is HttpRequestException or InvalidDataException or TimeoutException or OperationCanceledException))
            {
                File.Delete(bundle);
                source = source == UpdateSource.EdgeOne ? UpdateSource.GitHub : UpdateSource.EdgeOne;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw DownloadTimeout();
            }
        }
    }

    private static async Task DownloadPartsAsync(HttpClient http, Version version, string name, long size,
        IReadOnlyList<string> parts, FileStream output, UpdateDownloadKind kind, IProgress<UpdateDownloadProgress>? progress,
        CancellationToken ct)
    {
        // Only verified parts reach disk. A retry replaces just one buffer, not previously verified bytes.
        var handle = output.SafeFileHandle;
        var reported = new int[parts.Count];
        long total = 0;
        int last = 0;
        void Report(int index, int bytes, bool retry = false)
        {
            if (progress is null) return;
            lock (reported)
            {
                if (bytes > reported[index])
                {
                    total += bytes - reported[index];
                    reported[index] = bytes;
                }
                int percent = Math.Min(99, (int)(total * 100 / size));
                if (percent <= last && !retry) return;
                last = percent;
                progress.Report(new(kind, percent, UpdateSource.EdgeOne, retry));
            }
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, parts.Count), options, async (i, token) =>
        {
            string suffix = parts.Count > 1 ? FormattableString.Invariant($".part{i:D3}") : "";
            var address = new Uri($"{UpdateWebsite}releases/v{version}/{name}{suffix}");
            long offset = (long)i * PartSize;
            var buffer = new byte[(int)Math.Min(PartSize, size - offset)];
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await ReadPartAsync(http, address, buffer, n => Report(i, n), token).ConfigureAwait(false);
                    if (!Convert.ToHexString(SHA256.HashData(buffer)).Equals(parts[i], StringComparison.OrdinalIgnoreCase))
                        throw BadDownload();
                    break;
                }
                catch (Exception error) when (attempt == 0 && !token.IsCancellationRequested && IsEndpointFailure(error) &&
                    error is not HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Forbidden
                        or HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests })
                {
                    Report(i, 0, retry: true);
                    await Task.Delay(300, token).ConfigureAwait(false);
                }
            }
            await RandomAccess.WriteAsync(handle, buffer, offset, token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private static async Task ReadPartAsync(HttpClient http, Uri address, Memory<byte> destination, Action<int> report,
        CancellationToken ct)
    {
        using var response = await OpenDownloadAsync(http, address, destination.Length, 8, ct).ConfigureAwait(false);
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        int total = 0;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (total < destination.Length)
        {
            var count = await ReadWithTimeoutAsync(input, destination[total..], idle, ct).ConfigureAwait(false);
            if (count == 0) throw BadDownload();
            total += count;
            report(total);
        }
        if (await ReadWithTimeoutAsync(input, new byte[1], idle, ct).ConfigureAwait(false) != 0) throw BadDownload();
    }

    private static async Task DownloadGitHubAsync(HttpClient http, Uri address, long size, FileStream output,
        UpdateDownloadKind kind, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        using var response = await OpenDownloadAsync(http, address, size, 15, ct).ConfigureAwait(false);
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[128 * 1024];
        long total = 0;
        int last = 0;
        for (int n; (n = await ReadWithTimeoutAsync(input, buffer, idle, ct).ConfigureAwait(false)) > 0;)
        {
            total += n;
            if (total > size) throw BadDownload();
            await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            int percent = Math.Min(99, (int)(total * 100 / size));
            if (percent <= last) continue;
            progress?.Report(new(kind, percent, UpdateSource.GitHub));
            last = percent;
        }
        if (total != size) throw BadDownload();
    }

    private static async Task<HttpResponseMessage> OpenDownloadAsync(HttpClient http, Uri address, long expected,
        int seconds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var response = await GetAsync(http, address, timeout.Token).ConfigureAwait(false);
        try
        {
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is { } length && length != expected) throw BadDownload();
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static async ValueTask<int> ReadWithTimeoutAsync(Stream input, Memory<byte> buffer,
        CancellationTokenSource idle, CancellationToken ct)
    {
        idle.CancelAfter(TimeSpan.FromSeconds(12));
        try { return await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
        catch (IOException error) { throw new HttpRequestException(error.Message, error); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw DownloadTimeout(); }
        finally { idle.CancelAfter(Timeout.Infinite); }
    }

    private static TimeoutException DownloadTimeout() => new(T("下载更新超时，请检查网络后重试。",
        "The update download timed out. Check your connection and try again."));

    private static InvalidDataException BadDownload() => new(T("更新包的大小或 SHA-256 校验失败。请重新下载。",
        "The update failed the size or SHA-256 check. Download it again."));
}
