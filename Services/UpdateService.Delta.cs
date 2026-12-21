using System.IO.Compression;
using System.Text.Json;

namespace YoloStudio.Services;

internal static partial class UpdateService
{
    private const string DeltaInventoryFile = "YoloHelper-update-files.json";
    private const int MaxDeltaFiles = 1000;

    private static string DeltaAssetName(Version target, Version source) =>
        $"YoloHelper-{target}-from-{source}-win-x64-update.zip";

    private static UpdateDelta? ReadDelta(JsonElement manifest, Version current, long fullSize)
    {
        if (!manifest.TryGetProperty("delta", out var deltas) || deltas.ValueKind != JsonValueKind.Object ||
            !deltas.TryGetProperty($"v{current}", out var delta) ||
            !TryReadAssetIdentity(delta, "sha256", out long size, out var hash) || size >= fullSize) return null;
        return new UpdateDelta(current, size, hash, ReadParts(delta, size));
    }

    internal static async Task<IReadOnlyList<string>> StageDeltaArchiveAsync(string bundle, string directory,
        string installDirectory, Version version, CancellationToken ct, Action<int, int>? report = null)
    {
        ct.ThrowIfCancellationRequested();
        await using var package = File.OpenRead(bundle);
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        if (archive.Entries.Count is < 2 or > MaxDeltaFiles + 1) throw InvalidDelta();

        var metadata = archive.GetEntry(DeltaInventoryFile);
        if (metadata is null || metadata.Length is <= 0 or > MaxMetadata || IsArchiveLink(metadata)) throw InvalidDelta();
        await using var input = metadata.Open();
        using var inventory = await ReadMetadataAsync(input, ct).ConfigureAwait(false);
        var manifest = inventory.RootElement;
        if (manifest.ValueKind != JsonValueKind.Object ||
            !manifest.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object) throw InvalidDelta();

        var targets = new Dictionary<string, (long Size, string Hash)>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var file in files.EnumerateObject())
        {
            string relative = DeltaRelativePath(file.Name);
            var item = file.Value;
            var hash = ReadString(item, "sha256");
            if (!IsSha256(hash) || !item.TryGetProperty("size", out var sizeProperty) ||
                sizeProperty.ValueKind != JsonValueKind.Number || !sizeProperty.TryGetInt64(out long size) ||
                size < 0 || size > MaxExpanded - expanded || targets.Count >= MaxDeltaFiles ||
                !targets.TryAdd(relative, (size, hash))) throw InvalidDelta();
            expanded += size;
        }

        var changed = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (ReferenceEquals(entry, metadata)) continue;
            string relative = DeltaRelativePath(entry.FullName);
            if (IsArchiveLink(entry) || !targets.TryGetValue(relative, out var target) ||
                entry.Length != target.Size || !changed.TryAdd(relative, entry)) throw InvalidDelta();
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var buffer = new byte[128 * 1024];
        int verified = 0;
        foreach (var (relative, target) in targets)
        {
            ct.ThrowIfCancellationRequested();
            await using var source = changed.TryGetValue(relative, out var entry)
                ? entry.Open()
                : OpenInstalledFile(installDirectory, relative, target.Size);
            await StageFileAsync(source, root, relative, target.Size, target.Hash, buffer, ct).ConfigureAwait(false);
            report?.Invoke(++verified, targets.Count);
        }

        return ValidateStagedFiles(root, targets.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), version);
    }

    private static string DeltaRelativePath(string name)
    {
        if (!name.StartsWith(ApplicationFolder, StringComparison.Ordinal)) throw InvalidDelta();
        string relative = name[ApplicationFolder.Length..];
        return IsApplicationFile(relative) ? relative : throw InvalidDelta();
    }

    private static Stream OpenInstalledFile(string installDirectory, string relative, long size)
    {
        string path = Path.Combine(installDirectory, relative);
        UpdateInstaller.EnsurePlainPath(path);
        try
        {
            if (new FileInfo(path).Length != size) throw InvalidDelta();
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw InvalidDelta();
        }
    }

    private static InvalidDataException InvalidDelta() => new(T(
        "增量更新包或本地程序文件与发布信息不一致。",
        "The incremental package or local application files do not match the release metadata."));
}
