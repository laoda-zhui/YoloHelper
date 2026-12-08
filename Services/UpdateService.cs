using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace YoloStudio.Services;

internal sealed record UpdateRelease(Version Version, string Notes, Uri ReleasePage, long DownloadSize, string Sha256);
internal sealed record StagedUpdate(string Directory, IReadOnlyList<string> Files);

internal static class UpdateService
{
    private const string Repository = "https://github.com/laoda-zhui/YoloHelper/releases";
    private const string MetadataFile = "YoloHelper-update.json";
    private const string ApplicationFolder = "YoloHelper/";
    private const long MaxDownload = 256 * 1024 * 1024;
    private const long MaxExpanded = 512 * 1024 * 1024;
    private const int MaxMetadata = 512 * 1024;
    private const int MaxNotes = 64 * 1024;
    private static readonly Uri ManifestUrl = new($"{Repository}/latest/download/{MetadataFile}");
    private static readonly Uri ReleaseApi = new("https://api.github.com/repos/laoda-zhui/YoloHelper/releases/latest");
    public static Version CurrentVersion { get; } = ReleaseVersion(typeof(UpdateService).Assembly.GetName().Version!);
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly HashSet<string> Cultures = new(StringComparer.OrdinalIgnoreCase)
        { "cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant" };
    private static readonly HashSet<string> RootExtensions = new(StringComparer.OrdinalIgnoreCase) { ".dll", ".exe", ".json" };
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };
    private static readonly string[] RequiredFiles =
    [
        "YoloHelper.exe", "YoloHelper.dll", "YoloHelper.deps.json", "YoloHelper.runtimeconfig.json", "coreclr.dll",
        "hostfxr.dll", "hostpolicy.dll", "Worker/runner.py", "Worker/auto_annotation.py"
    ];

    public static Task<UpdateRelease?> CheckAsync(CancellationToken ct) => CheckAsync(Http, CurrentVersion, ct);

    internal static async Task<UpdateRelease?> CheckAsync(HttpClient http, Version currentVersion, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            return await CheckCoreAsync(http, ReleaseVersion(currentVersion), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("连接 GitHub 检查更新超时，请稍后重试。");
        }
    }

    private static async Task<UpdateRelease?> CheckCoreAsync(HttpClient http, Version currentVersion, CancellationToken ct)
    {
        using var manifestTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        manifestTimeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var manifestResponse = await GetAsync(http, ManifestUrl, manifestTimeout.Token).ConfigureAwait(false);
            if (manifestResponse.IsSuccessStatusCode)
            {
                using var manifest = await ReadMetadataAsync(manifestResponse.Content, manifestTimeout.Token).ConfigureAwait(false);
                var root = manifest.RootElement;
                var version = ReadVersion(root, "version");
                return version > currentVersion ? ReadRelease(root, version, "notes", "sha256") : null;
            }
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

        using var apiResponse = await GetAsync(http, ReleaseApi, ct).ConfigureAwait(false);
        if (!apiResponse.IsSuccessStatusCode)
            throw new InvalidOperationException($"无法读取 GitHub 发布信息（HTTP {(int)apiResponse.StatusCode}）。请稍后重试。");

        using var api = await ReadMetadataAsync(apiResponse.Content, ct).ConfigureAwait(false);
        var release = api.RootElement;
        if (release.ValueKind != JsonValueKind.Object ||
            !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !release.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.False)
            throw new InvalidDataException("GitHub 没有提供可安装的正式发布版本。");

        var latest = ReadVersion(release, "tag_name");
        if (latest <= currentVersion) return null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("正式发布中找不到 Windows x64 更新包。");

        var asset = assets.EnumerateArray().FirstOrDefault(item => ReadString(item, "name") == AssetName(latest));
        if (ReadString(asset, "browser_download_url") != AssetUrl(latest).AbsoluteUri || ReadString(asset, "state") != "uploaded")
            throw new InvalidDataException("正式发布中找不到已上传的 Windows x64 更新包。");

        return ReadRelease(asset, latest, "body", "digest", ReadString(release, "body"));
    }

    public static Task<StagedUpdate> DownloadAndStageAsync(UpdateRelease update, IProgress<int>? progress, CancellationToken ct) =>
        DownloadAndStageAsync(Http, update, progress, ct);

    internal static async Task<StagedUpdate> DownloadAndStageAsync(HttpClient http, UpdateRelease update, IProgress<int>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Directory.CreateTempSubdirectory("YoloHelper-update-").FullName;
        try
        {
            var bundle = Path.Combine(directory, "package.zip");
            await DownloadAsync(http, update, bundle, progress, ct).ConfigureAwait(false);
            var files = await StageArchiveAsync(bundle, directory, update.Version, ct).ConfigureAwait(false);
            File.Delete(bundle);
            return new StagedUpdate(directory, files);
        }
        catch
        {
            DeleteStage(directory);
            throw;
        }
    }

    public static void DeleteStage(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static async Task DownloadAsync(HttpClient http, UpdateRelease update, string bundle, IProgress<int>? progress,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            using var response = await GetAsync(http, AssetUrl(update.Version), timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (update.DownloadSize is <= 0 or > MaxDownload ||
                response.Content.Headers.ContentLength is { } declared && declared != update.DownloadSize)
                throw new InvalidDataException("下载内容的大小与发布信息不一致。");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var file = new FileStream(bundle, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int previousPercent = 0;
            progress?.Report(0);
            for (int count; (count = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0;)
            {
                total += count;
                if (total > update.DownloadSize) throw new InvalidDataException("下载内容超过发布信息中的大小。");
                hash.AppendData(buffer, 0, count);
                await file.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                int percent = (int)(total * 100 / update.DownloadSize);
                if (percent <= previousPercent) continue;
                progress?.Report(percent);
                previousPercent = percent;
            }

            if (total != update.DownloadSize || !Convert.ToHexString(hash.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包的 SHA-256 或大小校验失败。请重新下载。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("下载 GitHub 更新包超时，请稍后重试。");
        }
    }

    internal static async Task<IReadOnlyList<string>> StageArchiveAsync(string bundle, string directory, Version version, CancellationToken ct)
    {
        await using var package = File.OpenRead(bundle);
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        if (archive.Entries.Count is 0 or > 2048) throw new InvalidDataException("更新包文件数量异常。");

        var staged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var buffer = new byte[128 * 1024];
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName == ApplicationFolder || IsUpstreamArchive(entry.FullName)) continue;
            if (!entry.FullName.StartsWith(ApplicationFolder, StringComparison.Ordinal))
                throw new InvalidDataException("更新包包含超出应用目录的文件。");

            var relative = entry.FullName[ApplicationFolder.Length..];
            if (relative.EndsWith('/') && entry.Length == 0 && IsApplicationSubfolder(relative.TrimEnd('/'))) continue;
            if (!IsApplicationFile(relative) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 || !staged.Add(relative) ||
                entry.Length < 0 || entry.Length > MaxExpanded - expanded)
                throw new InvalidDataException("更新包包含无效路径、重复文件或异常大小。");

            var destination = Path.GetFullPath(Path.Combine(root, relative));
            if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包文件路径超出应用目录。");

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = entry.Open();
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
            long written = 0;
            for (int count; (count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
            {
                written += count;
                if (written > entry.Length) throw new InvalidDataException("更新包文件的实际大小与记录不一致。");
                await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            }
            if (written != entry.Length) throw new InvalidDataException("更新包文件内容不完整。");
            expanded += written;
        }

        if (RequiredFiles.Any(file => !staged.Contains(file) || new FileInfo(Path.Combine(root, file)).Length == 0))
            throw new InvalidDataException("更新包缺少应用程序或所需组件。");
        foreach (var file in new[] { "YoloHelper.exe", "YoloHelper.dll" })
        {
            var info = FileVersionInfo.GetVersionInfo(Path.Combine(root, file));
            var actual = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            if (actual != ReleaseVersion(version) || info.ProductName != "YoloHelper")
                throw new InvalidDataException("更新包内的应用程序版本与发布信息不一致。");
        }
        return staged.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool IsApplicationFile(string relativePath)
    {
        var segments = relativePath.Split('/');
        if (segments.Length is < 1 or > 2 || segments.Any(segment => !IsSimpleName(segment))) return false;

        var name = segments[^1];
        if (segments.Length == 1) return RootExtensions.Contains(Path.GetExtension(name));
        var folder = segments[0];
        if (folder.Equals("Worker", StringComparison.OrdinalIgnoreCase))
            return name.Equals("runner.py", StringComparison.OrdinalIgnoreCase) || name.Equals("auto_annotation.py", StringComparison.OrdinalIgnoreCase);
        if (folder.Equals("licenses", StringComparison.OrdinalIgnoreCase)) return name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
        return Cultures.Contains(folder) && name.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSimpleName(string value) => value.Length is > 0 and < 200 && value[^1] != '.' &&
        !ReservedNames.Contains(value.Split('.')[0]) && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');

    private static bool IsApplicationSubfolder(string path) => Cultures.Contains(path) ||
        path.Equals("Worker", StringComparison.OrdinalIgnoreCase) || path.Equals("licenses", StringComparison.OrdinalIgnoreCase);

    private static bool IsUpstreamArchive(string name)
    {
        const string prefix = "ultralytics-";
        return name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".zip", StringComparison.Ordinal) &&
            ParseVersion(name[prefix.Length..^4]) is not null;
    }

    private static UpdateRelease ReadRelease(JsonElement asset, Version version, string notesKey, string digestKey, string? notes = null)
    {
        var hash = ReadString(asset, digestKey);
        if (hash?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true) hash = hash[7..];
        if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit) ||
            !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
            !size.TryGetInt64(out long length) || length is <= 0 or > MaxDownload)
            throw new InvalidDataException("GitHub 发布缺少有效的更新包大小或 SHA-256 校验值。");

        notes = notes is { Length: > 0 } ? notes : ReadString(asset, notesKey);
        if (string.IsNullOrWhiteSpace(notes)) notes = "此版本没有附带更新日志。";
        if (notes.Length > MaxNotes) notes = notes[..MaxNotes];
        return new UpdateRelease(version, notes, new Uri($"{Repository}/tag/v{version}"), length, hash);
    }

    private static string? ReadString(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static Version ReadVersion(JsonElement element, string key) => ParseVersion(ReadString(element, key))
        ?? throw new InvalidDataException("GitHub 发布中的版本号格式无效。");

    private static Version? ParseVersion(string? value)
    {
        if (value?.StartsWith('v') == true) value = value[1..];
        return Version.TryParse(value, out var version) && version.Build >= 0 && version.Revision == -1 && version.ToString() == value
            ? version : null;
    }

    private static Version ReleaseVersion(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));
    private static string AssetName(Version version) => $"YoloHelper-{version}-win-x64.zip";
    private static Uri AssetUrl(Version version) => new($"{Repository}/download/v{version}/{AssetName(version)}");

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"YoloHelper/{CurrentVersion}");
        return client;
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri address, CancellationToken ct)
    {
        for (int redirects = 0; redirects < 6; redirects++)
        {
            if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
                address.Host is not ("github.com" or "api.github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("GitHub 返回了不受支持的更新地址。");

            var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return response;

            var next = response.Headers.Location;
            response.Dispose();
            if (next is null) break;
            address = new Uri(address, next);
        }
        throw new InvalidDataException("GitHub 更新地址重定向失败。");
    }

    private static async Task<JsonDocument> ReadMetadataAsync(HttpContent content, CancellationToken ct)
    {
        await using var input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var data = new MemoryStream();
        var buffer = new byte[8192];
        for (int count; (count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
        {
            if (data.Length + count > MaxMetadata) throw new InvalidDataException("GitHub 发布信息超过大小限制。");
            data.Write(buffer, 0, count);
        }
        data.Position = 0;
        try { return await JsonDocument.ParseAsync(data, cancellationToken: ct).ConfigureAwait(false); }
        catch (JsonException error) { throw new InvalidDataException("GitHub 发布信息格式不正确。", error); }
    }
}
