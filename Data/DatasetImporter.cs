using System.Security.Cryptography;

namespace YoloStudio.Data;

internal sealed record DatasetImportProgress(string Stage, int? Percent);
internal sealed record DatasetImportResult(AnnotationProject Snapshot, int? FirstImage, int Added, int Updated, int Skipped, string? CleanupWarning);

internal static class DatasetImporter
{
    private sealed record LocalEntry(string Name, bool IsDirectory, long Size, DateTime Modified);

    internal static string DestinationFor(AnnotationProject project) => Path.Combine(project.DirectoryPath, "datasets",
        $"yolo-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}");

    internal static DatasetImportResult Import(AnnotationProject project, string workspace, string source, string destination,
        IProgress<DatasetImportProgress> progress, CancellationToken ct)
    {
        source = FullPath(source);
        string projectDirectory = FullPath(project.DirectoryPath);
        workspace = FullPath(workspace);
        destination = FullPath(destination);
        string archiveParent = Path.Combine(projectDirectory, "datasets");
        string images = Path.Combine(projectDirectory, "images");
        string metadata = Path.Combine(projectDirectory, AnnotationProject.MetadataFile);
        if (!string.Equals(Path.GetDirectoryName(projectDirectory), Path.Combine(workspace, "projects"), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(destination), archiveParent, StringComparison.OrdinalIgnoreCase) || !File.Exists(metadata) ||
            IsInside(workspace, source) || IsInside(projectDirectory, source) || IsInside(images, source) || IsInside(source, archiveParent))
        {
            throw new InvalidOperationException(T("请选择独立的 YOLO 导出文件夹，不能移动工作目录、项目目录或已归档的数据集。",
                "Choose a separate YOLO export folder. The workspace, project folder, or an archived dataset cannot be moved."));
        }
        CheckPath(source);
        CheckPath(metadata);
        CheckPath(archiveParent);
        CheckPath(images);

        progress.Report(new(T("正在检查数据集…", "Checking dataset…"), null));
        var sourceEntries = ReadTree(source, ct);
        // Validate the format before making a potentially large archive copy.
        YoloDatasetReader.Read(source, project, ct);
        var originalMetadata = File.GetLastWriteTimeUtc(metadata);
        string staging = Path.Combine(projectDirectory, $".dataset-import-{Guid.NewGuid():N}");
        string archive = Path.Combine(staging, "archive");
        string stagedImages = Path.Combine(staging, "images");
        string heldSource = Path.Combine(Path.GetDirectoryName(source)!, $".yolo-import-{Path.GetFileName(destination)}");
        var placedImages = new List<string>();
        bool sourceHeld = false;
        bool archivePlaced = false;
        var snapshot = project.SnapshotForDatasetImport();
        int? firstImage = null;
        int added = 0, updated = 0, skipped = 0;
        try
        {
            Directory.CreateDirectory(archive);
            int previousPercent = -1;
            void Report(string stage, int percent)
            {
                if (percent == previousPercent) return;
                previousPercent = percent;
                progress.Report(new(stage, percent));
            }

            string copy = T("正在归档数据集", "Archiving dataset");
            Report(copy, 0);
            for (int index = 0; index < sourceEntries.Length; index++)
            {
                ct.ThrowIfCancellationRequested();
                LocalEntry entry = sourceEntries[index];
                string target = Path.Combine(archive, entry.Name);
                if (entry.IsDirectory) Directory.CreateDirectory(target);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine(source, entry.Name), target);
                }
                Report(copy, (int)(40L * (index + 1) / sourceEntries.Length));
            }

            var dataset = YoloDatasetReader.Read(archive, snapshot, ct);
            var categories = snapshot.Categories.ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);
            int[] classIds = dataset.ClassNames.Select(name => categories.TryGetValue(name, out var item)
                ? item.Id : snapshot.AddCategory(name).Id).ToArray();
            var indices = snapshot.Images.Select((image, index) => (image.Id, Index: index))
                .ToDictionary(item => item.Id, item => item.Index, StringComparer.OrdinalIgnoreCase);
            string reading = T("正在导入图片和标注", "Importing images and labels");
            progress.Report(new(reading, 40));
            ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
            Span<byte> signature = stackalloc byte[8];
            for (int index = 0; index < dataset.Samples.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var sample = dataset.Samples[index];
                using var file = File.OpenRead(sample.ImagePath);
                if (file.ReadAtLeast(signature, signature.Length, false) != signature.Length ||
                    !signature.SequenceEqual(pngSignature))
                    throw new InvalidDataException(T($"“{Path.GetFileName(sample.ImagePath)}”不是有效的 PNG 图片。",
                        $"“{Path.GetFileName(sample.ImagePath)}” is not a valid PNG image."));
                file.Position = 0;
                byte[] hash = SHA256.HashData(file);
                string id = Path.GetFileNameWithoutExtension(sample.ImagePath);
                id = id.Length == 64 && id.All(Uri.IsHexDigit) ? id.ToLowerInvariant() : Convert.ToHexStringLower(hash);
                file.Position = 0;
                var bitmap = ProjectImageFile.Decode(file);
                var labels = YoloDatasetReader.ReadLabels(sample, snapshot, bitmap.PixelWidth, bitmap.PixelHeight, classIds, ct);
                var replacement = new ProjectImage
                {
                    Id = id, FileName = id + ".png", OriginalName = Path.GetFileName(sample.ImagePath),
                    Width = bitmap.PixelWidth, Height = bitmap.PixelHeight, IsNegative = labels.Count == 0, Annotations = labels
                };
                string target = snapshot.GetImagePath(replacement);
                string stagedCopy = Path.Combine(stagedImages, replacement.FileName);
                string candidate = File.Exists(target) ? target : stagedCopy;
                if (File.Exists(candidate))
                {
                    using var existing = File.OpenRead(candidate);
                    if (!hash.AsSpan().SequenceEqual(SHA256.HashData(existing)))
                    {
                        existing.Position = 0;
                        // The same pixels can have different PNG encodings after a project import or export.
                        if (!ProjectImageFile.HasSamePixels(bitmap, ProjectImageFile.Decode(existing), ct))
                            throw new InvalidDataException(T(
                                $"图片编号重复，但两张图片的内容不同。\n\n{replacement.OriginalName}\n\n原数据集和项目文件未更改。",
                                $"Two images with the same ID have different content.\n\n{replacement.OriginalName}\n\nThe source dataset and project files are unchanged."));
                    }
                }
                else
                {
                    Directory.CreateDirectory(stagedImages);
                    File.Copy(sample.ImagePath, stagedCopy);
                }

                if (!indices.TryGetValue(id, out int imageIndex))
                {
                    firstImage ??= snapshot.Images.Count;
                    indices.Add(id, snapshot.Images.Count);
                    snapshot.Images.Add(replacement);
                    added++;
                }
                else
                {
                    var existing = snapshot.Images[imageIndex];
                    if (existing.Width != replacement.Width || existing.Height != replacement.Height)
                        throw new InvalidDataException(T("同编号图片的尺寸与项目记录不一致。", "An image dimension differs from the project record for the same ID."));
                    if (existing.IsNegative || existing.Annotations.Count > 0) skipped++;
                    else
                    {
                        replacement.OriginalName = existing.OriginalName;
                        snapshot.Images[imageIndex] = replacement;
                        firstImage ??= imageIndex;
                        updated++;
                    }
                }
                Report(reading, 40 + (int)(54L * (index + 1) / dataset.Samples.Count));
            }

            ct.ThrowIfCancellationRequested();
            progress.Report(new(T("正在保存项目并移动源目录…", "Saving the project and moving the source folder…"), 95));
            Directory.Move(source, heldSource);
            sourceHeld = true;
            if (!sourceEntries.SequenceEqual(ReadTree(heldSource, CancellationToken.None)))
                throw new IOException(T("导入期间原数据集发生了变化，请重新导入。", "The source dataset changed during import. Try importing it again."));
            if (!File.Exists(metadata) || File.GetLastWriteTimeUtc(metadata) != originalMetadata)
                throw new IOException(T("导入期间项目发生了变化，请重新打开项目。", "The project changed during import. Reopen the project and try again."));

            Directory.CreateDirectory(archiveParent);
            Directory.Move(archive, destination);
            archivePlaced = true;
            if (Directory.Exists(stagedImages))
            {
                Directory.CreateDirectory(images);
                foreach (string path in Directory.EnumerateFiles(stagedImages))
                {
                    string target = Path.Combine(images, Path.GetFileName(path));
                    File.Move(path, target);
                    placedImages.Add(target);
                }
            }
            snapshot.Save();
        }
        catch (Exception error)
        {
            if (sourceHeld)
            {
                try { Directory.Move(heldSource, source); }
                catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
                {
                    throw new IOException(T($"导入失败。原数据集仍保存在 {heldSource}。{error.Message}",
                        $"Import failed. The original dataset is still stored at {heldSource}. {error.Message}"), error);
                }
            }
            foreach (string path in placedImages)
            {
                try { File.Delete(path); }
                catch (Exception deleteError) when (deleteError is IOException or UnauthorizedAccessException) { }
            }
            if (archivePlaced) TryRemove(destination);
            throw;
        }
        finally { TryRemove(staging); }

        string? cleanupWarning = TryRemove(heldSource) ? null : T(
            $"导入已完成，部分原文件未能清理。请检查临时目录 {heldSource}。",
            $"Import is complete. Some of the original files could not be removed. Check the temporary folder {heldSource}.");
        progress.Report(new(T("导入完成", "Import complete"), 100));
        return new(snapshot, firstImage, added, updated, skipped, cleanupWarning);
    }

    private static LocalEntry[] ReadTree(string directory, CancellationToken ct)
    {
        var entries = new List<LocalEntry>();
        var remaining = new Stack<string>();
        remaining.Push(directory);
        while (remaining.TryPop(out string? folder))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                ct.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    string.Equals(Path.GetFileName(path), AnnotationProject.MetadataFile, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(T("数据集目录不能包含链接或项目文件。", "The dataset folder cannot contain links or project metadata."));
                var name = Path.GetRelativePath(directory, path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    entries.Add(new(name, true, 0, default));
                    remaining.Push(path);
                }
                else
                {
                    var file = new FileInfo(path);
                    entries.Add(new(name, false, file.Length, file.LastWriteTimeUtc));
                }
            }
        }
        return entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
    }

    private static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsInside(string path, string folder) => path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void CheckPath(string path)
    {
        for (string? item = path; item is not null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(T("导入路径不能经过链接目录。", "The import path cannot contain a link."));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static bool TryRemove(string directory)
    {
        try { Directory.Delete(directory, recursive: true); return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
