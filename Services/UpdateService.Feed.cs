using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace YoloStudio.Services;

internal static partial class UpdateService
{
    private const string MirrorHost = "update.huchengrui.me";
    internal const string UpdateWebsite = "https://" + MirrorHost + "/";
    private static readonly Uri MirrorFeed = new(UpdateWebsite + MetadataFile);
    private const int PartSize = 8 * 1024 * 1024;

    public static Task<UpdateRelease?> CheckAsync(CancellationToken ct, bool manual = false) =>
        CheckAsync(Http, CurrentVersion, ct, manual);

    internal static async Task<UpdateRelease?> CheckAsync(HttpClient http, Version currentVersion, CancellationToken ct,
        bool manual = false)
    {
        var current = ReleaseVersion(currentVersion);
        ct.ThrowIfCancellationRequested();
        var primary = await TryFeedAsync(http, MirrorFeed, UpdateSource.EdgeOne, current, 6, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (primary?.Version > current) return primary;
        if (primary?.Version == current && !manual) return null;

        // A manual check can catch a release that has reached GitHub but is still deploying to the mirror.
        bool currentOnMirror = primary?.Version == current;
        var secondary = await TryFeedAsync(http, ManifestUrl, UpdateSource.GitHub, current, currentOnMirror ? 3 : 8, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (secondary is not null) return secondary.Version > current ? secondary : null;
        if (currentOnMirror) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            // The API only locates a stable tag. Its notes and digests never replace a signed feed.
            using var response = await GetAsync(http, ReleaseApi, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var document = await ReadMetadataAsync(response.Content, timeout.Token).ConfigureAwait(false);
            var root = document.RootElement;
            var tag = ReadVersion(root, "tag_name");
            if (!root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                !root.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False)
                throw InvalidFeed();
            var release = await ReadFeedAsync(http, AssetUrl(tag, MetadataFile), UpdateSource.GitHub, current, timeout.Token)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (release.Version != tag) throw InvalidFeed();
            return release.Version > current ? release : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(T("检查更新超时。", "Checking for updates timed out."));
        }
    }

    private static async Task<UpdateRelease?> TryFeedAsync(HttpClient http, Uri uri, UpdateSource source,
        Version current, int seconds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            return await ReadFeedAsync(http, uri, source, current, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && IsEndpointFailure(error))
        {
            return null;
        }
    }

    private static async Task<UpdateRelease> ReadFeedAsync(HttpClient http, Uri uri, UpdateSource source, Version current,
        CancellationToken ct)
    {
        using var response = await GetAsync(http, uri, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var envelope = await ReadMetadataAsync(response.Content, ct).ConfigureAwait(false);
        var outer = envelope.RootElement;
        if (ReadString(outer, "payload") is not { } encoded || ReadString(outer, "signature") is not { Length: 88 } signature)
            throw InvalidFeed();

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(encoded);
            using var key = ECDsa.Create();
            using var resource = typeof(UpdateService).Assembly.GetManifestResourceStream("YoloHelper.UpdateSigningKey")
                ?? throw InvalidFeed();
            using var reader = new StreamReader(resource);
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(reader.ReadToEnd()), out _);
            if (!key.VerifyData(payload, Convert.FromBase64String(signature), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) throw InvalidFeed();
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            throw InvalidFeed();
        }

        using var data = new MemoryStream(payload, writable: false);
        using var manifest = await ReadMetadataAsync(data, ct).ConfigureAwait(false);
        var root = manifest.RootElement;
        if (ReadString(root, "product") != "YoloHelper-win-x64" ||
            !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out int format) || format != 1 ||
            !TryReadAssetIdentity(root, "sha256", out long size, out var hash)) throw InvalidFeed();
        var version = ReadVersion(root, "version");
        var notes = ReadLocalizedNotes(root, "notes", "notes_en") ?? T("此版本未附更新日志。", "This release has no notes.");
        var release = new UpdateRelease(version, notes, new Uri($"{Repository}/tag/v{version}"), size, hash)
        {
            Source = source, Parts = ReadParts(root, size),
            Delta = version > current ? ReadDelta(root, current, size) : null
        };
        if (version <= current) return release;
        return release with { Notes = ReadNotesHistory(root, current, release) ?? notes };
    }

    private static string[] ReadParts(JsonElement asset, long size)
    {
        if (!asset.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array ||
            parts.GetArrayLength() != (size + PartSize - 1) / PartSize) throw InvalidFeed();
        var hashes = new string[parts.GetArrayLength()];
        int i = 0;
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.String || part.GetString() is not { } hash || !IsSha256(hash)) throw InvalidFeed();
            hashes[i++] = hash;
        }
        return hashes;
    }

    private static InvalidDataException InvalidFeed() => new(T(
        "更新清单格式或签名验证失败。已停止更新，请稍后重试。",
        "The update manifest or signature is invalid. The update has stopped. Try again later."));
}
