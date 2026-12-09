using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace YoloStudio.Services;

internal sealed record UpdateRelease(Version Version, string Notes, Uri ReleasePage, long DownloadSize, string Sha256)
{
    public UpdateDelta? Delta { get; init; }
}
internal sealed record UpdateDelta(Version BaseVersion, long DownloadSize, string Sha256);
internal sealed record StagedUpdate(string Directory, IReadOnlyList<string> Files);
internal enum UpdateDownloadKind { Full, Incremental, FullFallback }
internal readonly record struct UpdateDownloadProgress(UpdateDownloadKind Kind, int Percent);

internal static partial class UpdateService
{
    private const string Repository = "https://github.com/laoda-zhui/YoloHelper/releases";
    private const string GiteeRepository = "https://gitee.com/laodazhui/yolo-helper";
    private const string GiteeRepositoryPath = "/laodazhui/yolo-helper/";
    private const string MetadataFile = "YoloHelper-update.json";
    private const string ApplicationFolder = "YoloHelper/";
    private const long MaxDownload = 256 * 1024 * 1024;
    private const long MaxExpanded = 512 * 1024 * 1024;
    private const int MaxMetadata = 512 * 1024;
    private const int MaxNotes = 64 * 1024;
    private static readonly Uri ManifestUrl = new($"{Repository}/latest/download/{MetadataFile}");
    private static readonly Uri GiteeManifestUrl = new($"{GiteeRepository}/raw/update-feed/{MetadataFile}");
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
        timeout.CancelAfter(TimeSpan.FromSeconds(28));
        try
        {
            var current = ReleaseVersion(currentVersion);
            var feeds = await Task.WhenAll(
                TryReadManifestAsync(http, GiteeManifestUrl, current, timeout.Token),
                TryReadManifestAsync(http, ManifestUrl, current, timeout.Token)).ConfigureAwait(false);
            var mirror = feeds[0];
            var github = feeds[1];

            if (github is null)
            {
                using var apiTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                if (mirror?.Version >= current) apiTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    github = await CheckGitHubApiAsync(http, current, apiTimeout.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (mirror?.Version >= current && !ct.IsCancellationRequested &&
                    (error is InvalidOperationException || IsEndpointFailure(error))) { }
            }

            ct.ThrowIfCancellationRequested();
            if (mirror?.Version > current && (github is null || mirror.Version >= github.Version)) return mirror;
            return github?.Version > current ? github : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(T("检查更新超时，请稍后重试。", "Checking for updates timed out. Please try again later."));
        }
    }

    private static async Task<UpdateRelease?> TryReadManifestAsync(HttpClient http, Uri address, Version currentVersion,
        CancellationToken ct)
    {
        using var manifestTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        manifestTimeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await GetAsync(http, address, manifestTimeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var manifest = await ReadMetadataAsync(response.Content, manifestTimeout.Token).ConfigureAwait(false);
            var root = manifest.RootElement;
            var version = ReadVersion(root, "version");
            var release = ReadRelease(root, version, "notes", "sha256", ReadLocalizedNotes(root, "notes", "notes_en"),
                fromGitee: address.Host == "gitee.com");
            if (version > currentVersion && ReadDelta(root, currentVersion, release.DownloadSize) is { } delta)
                release = release with { Delta = delta };
            return version > currentVersion && ReadNotesHistory(root, currentVersion, release) is { } history
                ? release with { Notes = history }
                : release;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && IsEndpointFailure(error))
        {
            return null;
        }
    }

    private static bool IsEndpointFailure(Exception error) =>
        error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException;

    private static async Task<UpdateRelease?> CheckGitHubApiAsync(HttpClient http, Version currentVersion, CancellationToken ct)
    {
        using var apiResponse = await GetAsync(http, ReleaseApi, ct).ConfigureAwait(false);
        if (!apiResponse.IsSuccessStatusCode)
            throw new InvalidOperationException(T(
                $"无法读取 GitHub 发布信息（HTTP {(int)apiResponse.StatusCode}）。请稍后重试。",
                $"Could not read the GitHub release (HTTP {(int)apiResponse.StatusCode}). Please try again later."));

        using var api = await ReadMetadataAsync(apiResponse.Content, ct).ConfigureAwait(false);
        var release = api.RootElement;
        if (release.ValueKind != JsonValueKind.Object ||
            !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !release.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.False)
            throw new InvalidDataException(T("GitHub 没有提供可安装的正式发布版本。", "GitHub did not provide an installable stable release."));

        var latest = ReadVersion(release, "tag_name");
        if (latest <= currentVersion) return null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(T("正式发布中找不到 Windows x64 更新包。", "The stable release is missing a Windows x64 update package."));

        var asset = assets.EnumerateArray().FirstOrDefault(item => ReadString(item, "name") == AssetName(latest));
        if (ReadString(asset, "browser_download_url") != AssetUrl(latest).AbsoluteUri || ReadString(asset, "state") != "uploaded")
            throw new InvalidDataException(T(
                "正式发布中找不到已上传的 Windows x64 更新包。",
                "The Windows x64 update package could not be found in the stable release assets."));

        var update = ReadRelease(asset, latest, "body", "digest", ReadString(release, "body"));
        string deltaName = DeltaAssetName(latest, currentVersion);
        var deltaAsset = assets.EnumerateArray().FirstOrDefault(item => ReadString(item, "name") == deltaName);
        if (ReadString(deltaAsset, "browser_download_url") == AssetUrl(latest, false, deltaName).AbsoluteUri &&
            ReadString(deltaAsset, "state") == "uploaded" &&
            TryReadAssetIdentity(deltaAsset, "digest", out long size, out var hash) && size < update.DownloadSize)
            return update with { Delta = new(currentVersion, size, hash) };
        return update;
    }

    private static string? ReadNotesHistory(JsonElement root, Version currentVersion, UpdateRelease release)
    {
        if (!root.TryGetProperty("history", out var history) || history.ValueKind != JsonValueKind.Array) return null;

        var notes = new SortedDictionary<Version, string>();
        foreach (var entry in history.EnumerateArray())
        {
            var version = ParseVersion(ReadString(entry, "version"));
            if (version is null || version <= currentVersion || version > release.Version) continue;
            if (ReadLocalizedNotes(entry, "notes", "notes_en") is { } body) notes.TryAdd(version, body);
        }
        if (notes.Count == 0) return null;
        notes.TryAdd(release.Version, ReadLocalizedNotes(root, "latest_notes", "latest_notes_en") ?? release.Notes);
        return string.Join("\n\n", notes.Select(entry => $"v{entry.Key}\n{entry.Value}"));
    }

    private static string? ReadLocalizedNotes(JsonElement entry, string chineseKey, string englishKey)
    {
        var preferred = ReadString(entry, IsChinese ? chineseKey : englishKey);
        if (!string.IsNullOrWhiteSpace(preferred)) return preferred.Trim();
        var fallback = ReadString(entry, IsChinese ? englishKey : chineseKey);
        return string.IsNullOrWhiteSpace(fallback) ? null : fallback.Trim();
    }

    public static Task<StagedUpdate> DownloadAndStageAsync(UpdateRelease update, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct) =>
        DownloadAndStageAsync(Http, update, progress, ct);

    internal static async Task<StagedUpdate> DownloadAndStageAsync(HttpClient http, UpdateRelease update,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct, string? installDirectory = null, Version? currentVersion = null)
    {
        ct.ThrowIfCancellationRequested();
        var installedVersion = currentVersion ?? CurrentVersion;
        if (update.Delta is { } delta && delta.BaseVersion == installedVersion &&
            delta.DownloadSize > 0 && delta.DownloadSize < update.DownloadSize && update.Version > installedVersion)
        {
            try
            {
                return await DownloadPackageAsync(http, update, delta, UpdateDownloadKind.Incremental, progress, ct,
                    installDirectory ?? AppContext.BaseDirectory).ConfigureAwait(false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && (IsEndpointFailure(error) || error is UnauthorizedAccessException))
            {
                return await DownloadPackageAsync(http, update, null, UpdateDownloadKind.FullFallback, progress, ct).ConfigureAwait(false);
            }
        }
        return await DownloadPackageAsync(http, update, null, UpdateDownloadKind.Full, progress, ct).ConfigureAwait(false);
    }

    private static async Task<StagedUpdate> DownloadPackageAsync(HttpClient http, UpdateRelease update, UpdateDelta? delta,
        UpdateDownloadKind kind, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct, string? installDirectory = null)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Directory.CreateTempSubdirectory("YoloHelper-update-").FullName;
        try
        {
            var bundle = Path.Combine(directory, "package.zip");
            bool fromGitee = update.ReleasePage.Host == "gitee.com";
            string name = delta is null ? AssetName(update.Version) : DeltaAssetName(update.Version, delta.BaseVersion);
            long size = delta?.DownloadSize ?? update.DownloadSize;
            string hash = delta?.Sha256 ?? update.Sha256;
            try
            {
                await DownloadAsync(http, size, hash, AssetUrl(update.Version, fromGitee, name), bundle, kind, progress, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && IsEndpointFailure(error))
            {
                File.Delete(bundle);
                await DownloadAsync(http, size, hash, AssetUrl(update.Version, !fromGitee, name), bundle, kind, progress, ct).ConfigureAwait(false);
            }
            var files = delta is null
                ? await StageArchiveAsync(bundle, directory, update.Version, ct).ConfigureAwait(false)
                : await StageDeltaArchiveAsync(bundle, directory, installDirectory!, update.Version, ct).ConfigureAwait(false);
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

    private static async Task DownloadAsync(HttpClient http, long size, string sha256, Uri address, string bundle,
        UpdateDownloadKind kind, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            progress?.Report(new(kind, 0));
            using var headersTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            headersTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await GetAsync(http, address, headersTimeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (size is <= 0 or > MaxDownload || response.Content.Headers.ContentLength is { } declared && declared != size)
                throw new InvalidDataException(T("下载内容的大小与发布信息不一致。", "The download size does not match the release metadata."));

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var file = new FileStream(bundle, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int previousPercent = 0;
            for (int count; (count = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0;)
            {
                total += count;
                if (total > size) throw new InvalidDataException(T(
                    "下载内容超过发布信息中的大小。",
                    "The download exceeds the size listed in the release metadata."));
                hash.AppendData(buffer, 0, count);
                await file.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                int percent = (int)(total * 100 / size);
                if (percent <= previousPercent) continue;
                progress?.Report(new(kind, percent));
                previousPercent = percent;
            }

            if (total != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(T(
                    "更新包的 SHA-256 或大小校验失败。请重新下载。",
                    "The update package failed the SHA-256 or size check. Download it again."));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException(T($"下载更新包超时（{address.Host}）。", $"Downloading the update from {address.Host} timed out."));
        }
    }

    internal static async Task<IReadOnlyList<string>> StageArchiveAsync(string bundle, string directory, Version version, CancellationToken ct)
    {
        await using var package = File.OpenRead(bundle);
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        if (archive.Entries.Count is 0 or > 2048) throw new InvalidDataException(T(
            "更新包文件数量异常。",
            "The update package contains an invalid number of files."));

        var staged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var buffer = new byte[128 * 1024];
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName == ApplicationFolder || IsUpstreamArchive(entry.FullName)) continue;
            if (!entry.FullName.StartsWith(ApplicationFolder, StringComparison.Ordinal))
                throw new InvalidDataException(T("更新包包含超出应用目录的文件。", "The update package contains files outside the application directory."));

            var relative = entry.FullName[ApplicationFolder.Length..];
            if (relative.EndsWith('/') && entry.Length == 0 && IsApplicationSubfolder(relative.TrimEnd('/'))) continue;
            if (!IsApplicationFile(relative) || IsArchiveLink(entry) || !staged.Add(relative) ||
                entry.Length < 0 || entry.Length > MaxExpanded - expanded)
                throw new InvalidDataException(T(
                    "更新包包含无效路径、重复文件或异常大小。",
                    "The update package contains invalid paths, duplicate files, or invalid file sizes."));

            await using var input = entry.Open();
            await StageFileAsync(input, root, relative, entry.Length, null, buffer, ct).ConfigureAwait(false);
            expanded += entry.Length;
        }

        return ValidateStagedFiles(root, staged, version);
    }

    private static IReadOnlyList<string> ValidateStagedFiles(string root, IReadOnlySet<string> staged, Version version)
    {
        if (RequiredFiles.Any(file => !staged.Contains(file) || new FileInfo(Path.Combine(root, file)).Length == 0))
            throw new InvalidDataException(T("更新包缺少应用程序或所需组件。", "The update package is missing the application or required components."));
        foreach (var file in new[] { "YoloHelper.exe", "YoloHelper.dll" })
        {
            var info = FileVersionInfo.GetVersionInfo(Path.Combine(root, file));
            var actual = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            if (actual != ReleaseVersion(version) || info.ProductName != "YoloHelper")
                throw new InvalidDataException(T(
                    "更新包内的应用程序版本与发布信息不一致。",
                    "The application version inside the update package does not match the release metadata."));
        }
        return staged.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task StageFileAsync(Stream input, string root, string relative, long size, string? sha256,
        byte[] buffer, CancellationToken ct)
    {
        var destination = Path.GetFullPath(Path.Combine(root, relative));
        if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T("更新包文件路径超出应用目录。", "An update file path points outside the application directory."));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var hash = sha256 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
        long written = 0;
        for (int count; (count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
        {
            written += count;
            if (written > size) throw new InvalidDataException(T(
                "更新包文件的实际大小与记录不一致。",
                "An update file size does not match the archive metadata."));
            hash?.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
        }
        if (written != size || hash is not null &&
            !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T("更新文件的内容或校验值不一致。", "An update file is incomplete or has an invalid checksum."));
    }

    private static bool IsArchiveLink(ZipArchiveEntry entry) => (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
        ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000;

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

    private static UpdateRelease ReadRelease(JsonElement asset, Version version, string notesKey, string digestKey,
        string? notes = null, bool fromGitee = false)
    {
        if (!TryReadAssetIdentity(asset, digestKey, out long length, out var hash))
            throw new InvalidDataException(T(
                "发布信息缺少有效的更新包大小或 SHA-256 校验值。",
                "The release is missing a valid package size or SHA-256 checksum."));

        if (string.IsNullOrWhiteSpace(notes)) notes = ReadString(asset, notesKey);
        if (string.IsNullOrWhiteSpace(notes)) notes = T("此版本没有附带更新日志。", "This version has no release notes.");
        if (notes.Length > MaxNotes) notes = notes[..MaxNotes];
        var releasePage = fromGitee ? $"{GiteeRepository}/releases/tag/v{version}" : $"{Repository}/tag/v{version}";
        return new UpdateRelease(version, notes, new Uri(releasePage), length, hash);
    }

    private static bool TryReadAssetIdentity(JsonElement asset, string digestKey, out long length, [NotNullWhen(true)] out string? hash)
    {
        length = 0;
        hash = ReadString(asset, digestKey);
        if (hash?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true) hash = hash[7..];
        return IsSha256(hash) && asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number &&
            size.TryGetInt64(out length) && length is > 0 and <= MaxDownload;
    }

    private static bool IsSha256([NotNullWhen(true)] string? hash) =>
        hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);

    private static string? ReadString(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static Version ReadVersion(JsonElement element, string key) => ParseVersion(ReadString(element, key))
        ?? throw new InvalidDataException(T("发布信息中的版本号格式无效。", "The release version is invalid."));

    private static Version? ParseVersion(string? value)
    {
        if (value?.StartsWith('v') == true) value = value[1..];
        return Version.TryParse(value, out var version) && version.Build >= 0 && version.Revision == -1 && version.ToString() == value
            ? version : null;
    }

    private static Version ReleaseVersion(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));
    private static string AssetName(Version version) => $"YoloHelper-{version}-win-x64.zip";
    private static Uri AssetUrl(Version version, bool fromGitee = false, string? name = null) =>
        new($"{(fromGitee ? $"{GiteeRepository}/releases" : Repository)}/download/v{version}/{name ?? AssetName(version)}");

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"YoloHelper/{CurrentVersion}");
        return client;
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri address, CancellationToken ct)
    {
        bool fromGitee = address.Host == "gitee.com";
        for (int redirects = 0; redirects < 6; redirects++)
        {
            if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
                !IsTrustedUpdateAddress(address, fromGitee))
                throw new InvalidDataException(T("更新服务器返回了不受支持的地址。", "The update server returned an unsupported URL."));

            var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return response;

            var next = response.Headers.Location;
            response.Dispose();
            if (next is null) break;
            address = new Uri(address, next);
        }
        throw new InvalidDataException(T("更新地址重定向失败。", "The update URL could not be redirected."));
    }

    private static bool IsTrustedUpdateAddress(Uri address, bool fromGitee) => fromGitee
        ? address.Host switch
        {
            "gitee.com" or "raw.giteeusercontent.com" => address.AbsolutePath.StartsWith(GiteeRepositoryPath, StringComparison.Ordinal),
            "foruda.gitee.com" => address.AbsolutePath.StartsWith("/attach_file/", StringComparison.Ordinal),
            _ => false
        }
        : address.Host is "github.com" or "api.github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static async Task<JsonDocument> ReadMetadataAsync(HttpContent content, CancellationToken ct)
    {
        await using var input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await ReadMetadataAsync(input, ct).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ReadMetadataAsync(Stream input, CancellationToken ct)
    {
        using var data = new MemoryStream();
        var buffer = new byte[8192];
        for (int count; (count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
        {
            if (data.Length + count > MaxMetadata) throw new InvalidDataException(T(
                "发布信息超过大小限制。",
                "The release metadata exceeds the size limit."));
            data.Write(buffer, 0, count);
        }
        data.Position = 0;
        try { return await JsonDocument.ParseAsync(data, cancellationToken: ct).ConfigureAwait(false); }
        catch (JsonException error) { throw new InvalidDataException(T("发布信息格式不正确。", "The release metadata is malformed."), error); }
    }
}
