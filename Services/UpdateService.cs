using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace YoloStudio.Services;

internal sealed record UpdateRelease(Version Version, string Notes, Uri ReleasePage, long DownloadSize, string Sha256)
{
    public UpdateDelta? Delta { get; init; }
    public required IReadOnlyList<string> Parts { get; init; }
    public required UpdateSource Source { get; init; }
}
internal sealed record UpdateDelta(Version BaseVersion, long DownloadSize, string Sha256, IReadOnlyList<string> Parts);
internal sealed record StagedUpdate(string Directory, IReadOnlyList<string> Files);
internal enum UpdateDownloadKind { Full, Incremental, FullFallback }
internal enum UpdateSource { EdgeOne, GitHub }
internal readonly record struct UpdateDownloadProgress(UpdateDownloadKind Kind, int Percent, UpdateSource Source,
    bool Retrying = false, int VerifiedFiles = 0, int TotalFiles = 0);

internal static partial class UpdateService
{
    private const string Repository = "https://github.com/laoda-zhui/YoloHelper/releases";
    private const string MetadataFile = "YoloHelper-stable.json";
    private const string ApplicationFolder = "YoloHelper/";
    private const long MaxDownload = 256 * 1024 * 1024;
    private const long MaxExpanded = 512 * 1024 * 1024;
    private const int MaxMetadata = 512 * 1024;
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

    private static bool IsEndpointFailure(Exception error) =>
        error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or TimeoutException;

    internal static bool IsUpdateNetworkFailure(Exception error) => error switch
    {
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: HttpStatusCode code } => (int)code is 403 or 404 or 407 or 408 or 429 or >= 500 and < 600,
        HttpIOException or SocketException or TimeoutException => true,
        IOException { InnerException: { } cause } => IsUpdateNetworkFailure(cause),
        _ => false,
    };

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
        var installedVersion = ReleaseVersion(currentVersion ?? CurrentVersion);
        if (update.Version <= installedVersion) throw InvalidFeed();
        if (update.Delta is { } delta && delta.BaseVersion == installedVersion &&
            delta.DownloadSize > 0 && delta.DownloadSize < update.DownloadSize)
        {
            try
            {
                return await DownloadPackageAsync(http, update, delta, UpdateDownloadKind.Incremental, progress, ct,
                    installDirectory ?? AppContext.BaseDirectory).ConfigureAwait(false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException
                or TimeoutException or InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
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
            string name = delta is null ? AssetName(update.Version) : DeltaAssetName(update.Version, delta.BaseVersion);
            long size = delta?.DownloadSize ?? update.DownloadSize;
            string hash = delta?.Sha256 ?? update.Sha256;
            var source = await DownloadAsync(http, update, name, size, hash, delta?.Parts ?? update.Parts, bundle, kind, progress, ct)
                .ConfigureAwait(false);
            int last = -1;
            void Verification(int done, int count)
            {
                int percent = done * 100 / count;
                if (percent == last) return;
                last = percent;
                progress?.Report(new(kind, 100, source, VerifiedFiles: done, TotalFiles: count));
            }
            var files = delta is null
                ? await StageArchiveAsync(bundle, directory, update.Version, ct, Verification).ConfigureAwait(false)
                : await StageDeltaArchiveAsync(bundle, directory, installDirectory!, update.Version, ct, Verification).ConfigureAwait(false);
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

    internal static async Task<IReadOnlyList<string>> StageArchiveAsync(string bundle, string directory, Version version,
        CancellationToken ct, Action<int, int>? report = null)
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
            report?.Invoke(staged.Count, archive.Entries.Count);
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

    private static string? ReadString(JsonElement element, string key)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(key, out var property) ||
            property.ValueKind != JsonValueKind.String) return null;
        try { return property.GetString(); }
        catch (InvalidOperationException error)
        {
            throw new InvalidDataException(T("更新信息中的文本无效。", "Invalid text in the update metadata."), error);
        }
    }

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
    private static Uri AssetUrl(Version version, string? name = null) =>
        new($"{Repository}/download/v{version}/{name ?? AssetName(version)}");

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"YoloHelper/{CurrentVersion}");
        return client;
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri address, CancellationToken ct)
    {
        if (address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 && address.Host == MirrorHost)
        {
            // A mirror must serve bytes directly. Only GitHub release downloads need redirects.
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (address.AbsolutePath.EndsWith(".json", StringComparison.Ordinal))
                request.Headers.CacheControl = new() { NoCache = true };
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        for (int redirects = 0; redirects < 6; redirects++)
        {
            if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
                address.Host is not ("github.com" or "api.github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException(T("更新服务器返回了不受支持的地址。", "The update server returned an unsupported URL."));

            var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return response;

            var next = response.Headers.Location;
            response.Dispose();
            if (next is null) break;
            if (!Uri.TryCreate(address, next, out var target)) break;
            address = target;
        }
        throw new InvalidDataException(T("更新地址重定向失败。", "The update URL could not be redirected."));
    }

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
        try { return await JsonDocument.ParseAsync(data, new JsonDocumentOptions { AllowDuplicateProperties = false }, ct).ConfigureAwait(false); }
        catch (JsonException error) { throw new InvalidDataException(T("发布信息格式不正确。", "The release metadata is malformed."), error); }
    }
}
