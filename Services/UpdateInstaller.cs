using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace YoloStudio.Services;

internal static class UpdateInstaller
{
    internal const string ApplyArgument = "--apply-update";
    internal const string RestartArgument = "--finish-update";
    private const string ProductFile = "YoloHelper.exe";
    private const string JobPrefix = "YoloHelper-install-";
    private const string InstallLock = ".yolohelper-update.lock";

    private sealed record UpdateFile(string Name, string Sha256);
    private sealed record UpdatePlan(string InstallDirectory, int ProcessId, long ProcessStartUtc, string CurrentVersion,
        UpdateFile[] Files);
    private sealed record AppliedFile(string Destination, string? Backup);

    public static Task StartAsync(string stagedAppDirectory, CancellationToken ct) => Task.Run(() =>
    {
        var install = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var app = Path.Combine(install, ProductFile);
        if (Path.GetPathRoot(install)?.Length != 3 ||
            !string.Equals(Environment.ProcessPath, app, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(install, "coreclr.dll")))
            throw new InvalidOperationException(T(
                "请在本机磁盘上安装或完整解压 YoloHelper，再启动应用安装更新。",
                "To install updates, first run YoloHelper from a complete installation or portable package on a local disk."));

        EnsurePlainPath(install);
        EnsurePlainPath(stagedAppDirectory);
        using (OpenInstallLock(install)) { }

        var job = Path.Combine(Path.GetTempPath(), JobPrefix + Guid.NewGuid().ToString("N"));
        EnsurePlainPath(job);
        Directory.CreateDirectory(job);
        try
        {
            var incoming = Path.Combine(job, "incoming");
            Directory.Move(stagedAppDirectory, incoming);
            var helper = Directory.CreateDirectory(Path.Combine(job, "helper")).FullName;
            var entries = new List<UpdateFile>();
            foreach (var file in Directory.EnumerateFiles(incoming, "*", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetRelativePath(incoming, file).Replace('\\', '/');
                if (!UpdateService.IsApplicationFile(name)) throw new InvalidDataException(T(
                    $"更新包文件路径无效。{name}",
                    $"Invalid path in the update package. {name}"));
                entries.Add(new UpdateFile(name, HashFile(file)));
            }
            ValidateFiles(entries);

            // The helper uses the running version and stays outside the directory being updated.
            foreach (var file in Directory.EnumerateFiles(install))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                if (!UpdateService.IsApplicationFile(name)) continue;
                EnsurePlainPath(file);
                File.Copy(file, Path.Combine(helper, name));
            }

            using var current = Process.GetCurrentProcess();
            var plan = new UpdatePlan(install, current.Id, current.StartTime.ToUniversalTime().Ticks,
                ReadVersion(app).ToString(), entries.ToArray());
            File.WriteAllText(Path.Combine(job, "plan.json"), JsonSerializer.Serialize(plan));
            ct.ThrowIfCancellationRequested();
            StartProcess(Path.Combine(helper, ProductFile), helper, ApplyArgument, job);
        }
        catch
        {
            TryDeleteJob(job);
            throw;
        }
    }, ct);

    internal static async Task<int> RunHelperAsync(string[] arguments)
    {
        try
        {
            if (arguments is not [ApplyArgument, var job] || !IsJobDirectory(job) ||
                !string.Equals(Environment.ProcessPath, Path.Combine(job, "helper", ProductFile), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(T("无效的更新任务。", "The update task is invalid."));

            UpdatePlan plan = ReadPlan(job);
            var app = Path.Combine(plan.InstallDirectory, ProductFile);
            string? failure = null;
            bool restartOld = true;
            using (OpenInstallLock(plan.InstallDirectory))
            {
                if (!await WaitForOriginalAsync(plan, app))
                    throw new InvalidOperationException(T(
                        "原程序仍在运行，已取消更新。请关闭其它 YoloHelper 窗口后重试。",
                        "The original application is still running. Close other YoloHelper windows and try again."));

                try
                {
                    var oldVersion = ReadVersion(app);
                    var incomingVersion = ReadVersion(Path.Combine(job, "incoming", ProductFile));
                    if (oldVersion.ToString() != plan.CurrentVersion || incomingVersion <= oldVersion)
                        throw new InvalidDataException(T("程序版本已变化，请重新检查更新。", "The application version changed. Check for updates again."));

                    failure = await Task.Run(() => ApplyFiles(job, plan));
                }
                catch (AggregateException error)
                {
                    failure = T(
                        $"部分文件未能恢复。原文件备份位于：\n{Path.Combine(job, "backup")}\n\n{error.Message}",
                        $"Some files could not be restored. The original files are backed up at\n{Path.Combine(job, "backup")}\n\n{error.Message}");
                    restartOld = false;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
                {
                    failure = error.Message;
                }
            }

            if (failure is not null)
                MessageDialog.ShowNotice(null, T("YoloHelper 更新失败", "YoloHelper update failed"), failure, warning: true);
            if (failure is null || restartOld)
            {
                File.WriteAllText(Path.Combine(job, "completed"), "");
                StartProcess(app, plan.InstallDirectory, RestartArgument, job, failure is null ? "updated" : "failed");
            }
            return failure is null ? 0 : 1;
        }
        catch (Exception error)
        {
            MessageDialog.ShowNotice(null, T("YoloHelper 更新失败", "YoloHelper update failed"), error.Message, warning: true);
            return 1;
        }
    }

    private static string? ApplyFiles(string job, UpdatePlan plan)
    {
        var changes = new List<AppliedFile>();
        string? pendingFile = null;
        try
        {
            foreach (var file in plan.Files)
            {
                var source = Path.Combine(job, "incoming", file.Name);
                var destination = Path.Combine(plan.InstallDirectory, file.Name);
                EnsurePlainPath(source);
                EnsurePlainPath(destination);
                if (HashFile(source) != file.Sha256) throw new InvalidDataException(T(
                    $"更新文件校验失败。{file.Name}",
                    $"Update file verification failed. {file.Name}"));
                if (File.Exists(destination) && HashFile(destination) == file.Sha256) continue;

                string? backup = null;
                if (File.Exists(destination))
                {
                    backup = Path.Combine(job, "backup", file.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(destination, backup);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                pendingFile = TemporarySibling(destination);
                File.Copy(source, pendingFile);
                File.Move(pendingFile, destination, overwrite: true);
                changes.Add(new AppliedFile(destination, backup));
                pendingFile = null;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (pendingFile is not null) TryDeleteFile(pendingFile);
            var rollbackErrors = new List<Exception>();
            foreach (var change in changes.AsEnumerable().Reverse())
            {
                try
                {
                    EnsurePlainPath(change.Destination);
                    if (change.Backup is null) File.Delete(change.Destination);
                    else ReplaceFromBackup(change.Backup, change.Destination);
                }
                catch (Exception rollbackError) when (rollbackError is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    rollbackErrors.Add(rollbackError);
                }
            }
            if (rollbackErrors.Count > 0)
                throw new AggregateException(T(
                    "恢复旧版本时发生错误。",
                    "An error occurred while restoring the previous version."), rollbackErrors.Prepend(error));
            return T($"更新未完成，已保留原版本。\n\n{error.Message}", $"The update could not finish. The previous version was preserved.\n\n{error.Message}");
        }
    }

    private static UpdatePlan ReadPlan(string job)
    {
        EnsurePlainPath(job);
        var planFile = Path.Combine(job, "plan.json");
        EnsurePlainPath(planFile);
        using var input = File.OpenRead(planFile);
        if (input.Length > 1_000_000 || JsonSerializer.Deserialize<UpdatePlan>(input) is not { } plan ||
            !Path.IsPathFullyQualified(plan.InstallDirectory) || Path.GetPathRoot(plan.InstallDirectory)?.Length != 3 ||
            !Directory.Exists(plan.InstallDirectory) || plan.Files is null)
            throw new InvalidDataException(T("更新任务内容无效。", "The update task contents are invalid."));

        EnsurePlainPath(plan.InstallDirectory);
        EnsurePlainPath(Path.Combine(plan.InstallDirectory, ProductFile));
        ValidateFiles(plan.Files);
        return plan;
    }

    private static void ValidateFiles(IReadOnlyCollection<UpdateFile> files)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (files.Count is < 4 or > 1000 || files.Any(file => file is null ||
            !UpdateService.IsApplicationFile(file.Name) || !names.Add(file.Name) ||
            file.Sha256 is not { Length: 64 } || !file.Sha256.All(Uri.IsHexDigit)) ||
            !names.IsSupersetOf([ProductFile, "YoloHelper.dll", "YoloHelper.deps.json", "coreclr.dll"]))
            throw new InvalidDataException(T("更新包缺少必要的程序文件，或包含无效路径。", "The update package is missing required files or contains invalid paths."));
    }

    private static async Task<bool> WaitForOriginalAsync(UpdatePlan plan, string executable)
    {
        try
        {
            using var process = Process.GetProcessById(plan.ProcessId);
            if (process.StartTime.ToUniversalTime().Ticks != plan.ProcessStartUtc) return true;
            if (!string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(T("更新任务与当前程序不匹配。", "The update task does not match the running application."));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (OperationCanceledException) { return false; }
        return true;
    }

    private static FileStream OpenInstallLock(string install)
    {
        var path = Path.Combine(install, InstallLock);
        EnsurePlainPath(path);
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(T(
                "无法锁定程序目录。请关闭其它 YoloHelper 进程，并确认当前用户有权限写入程序目录。",
                "Could not lock the application directory. Close other YoloHelper processes and check that your Windows account can write to the application folder."), error);
        }
    }

    internal static void EnsurePlainPath(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(T(
                        "更新目录不能经过链接或重解析目录，请在本机磁盘的普通目录手动安装或解压新版。",
                        "The update directory contains a link or reparse point. Install or extract the new version to a regular folder on a local disk."));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static string TemporarySibling(string destination) =>
        Path.Combine(Path.GetDirectoryName(destination)!, $".yolohelper-{Guid.NewGuid():N}.tmp");

    private static void ReplaceFromBackup(string backup, string destination)
    {
        var temporary = TemporarySibling(destination);
        try
        {
            File.Copy(backup, temporary);
            File.Move(temporary, destination, overwrite: true);
        }
        finally { TryDeleteFile(temporary); }
    }

    private static Version ReadVersion(string executable)
    {
        var version = FileVersionInfo.GetVersionInfo(executable);
        return new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart, version.FilePrivatePart);
    }

    private static string HashFile(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static void StartProcess(string executable, string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = workingDirectory };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException(T(
            "无法启动 YoloHelper 更新进程。",
            "Could not start the YoloHelper update process."));
    }

    private static bool IsJobDirectory(string path) => Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(path) is { Length: > 32 } name && name.StartsWith(JobPrefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(name[JobPrefix.Length..], "N", out _);

    internal static async Task CleanCompletedJobAsync(string job)
    {
        if (!IsJobDirectory(job)) return;
        try
        {
            EnsurePlainPath(job);
            if (!File.Exists(Path.Combine(job, "completed"))) return;
            for (int retry = 0; retry < 15 && !TryDeleteJob(job); retry++) await Task.Delay(350);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
    }

    private static bool TryDeleteJob(string job)
    {
        try { Directory.Delete(job, recursive: true); return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void TryDeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
