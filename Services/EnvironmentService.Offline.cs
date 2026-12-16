using System.IO.Compression;
using System.Security.Cryptography;

namespace YoloStudio.Services;

public sealed partial class EnvironmentService
{
    internal static bool CanPack(EnvironmentStatus env) =>
        File.Exists(Path.Combine(env.Prefix, "conda-meta", "history")) &&
        !File.Exists(Path.Combine(env.Prefix, "Scripts", "conda.exe")) &&
        Path.GetDirectoryName(env.PythonExecutable)?.Equals(Path.GetFullPath(env.Prefix), StringComparison.OrdinalIgnoreCase) == true;

    internal async Task<string> PackAsync(EnvironmentStatus env, string folder, Action<string> log, CancellationToken ct)
    {
        if (!CanPack(env) || Path.GetFullPath(folder).StartsWith(Path.TrimEndingDirectorySeparator(env.Prefix) + "\\", StringComparison.OrdinalIgnoreCase)
            || Path.TrimEndingDirectorySeparator(folder).Equals(env.Prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("请选用独立 Conda 环境并保存到环境之外。", "Use a standalone Conda environment and save outside it."));
        var work = Directory.CreateDirectory(Path.Combine(_root, "temp", "pack-" + Guid.NewGuid().ToString("N"))).FullName;
        var file = Path.Combine(folder, $"YoloHelper-env-{Guid.NewGuid():N}.zip");
        var tmp = file + ".partial";
        try
        {
            if (await InstallPipAsync(env, ["--target", work, "--no-deps", "conda-pack==0.8.1", "setuptools==75.8.0"], log, ct) != 0)
                throw new IOException(T("下载打包工具失败，请检查网络。", "Could not download conda-pack. Check connectivity."));
            log(T("正在打包环境，请保留足够临时空间。", "Packing environment. Leave space for temporary files."));
            var pack = CreatePythonStartInfo(env, ["-c", "from conda_pack.cli import main; main()", "-p", env.Prefix, "-o", tmp, "--format", "zip", "--compress-level", "1"]);
            pack.Environment["PYTHONPATH"] = work;
            pack.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            if (await RunAsync(pack, log, ct) != 0)
                throw new IOException(T("环境无法打包，请检查日志中的可编辑安装或缺失文件。", "Packing failed. Check the log for editable installs or missing files."));
            string digest;
            using (var stream = File.OpenRead(tmp))
                digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, file);
            try { File.WriteAllText(file + ".sha256", digest); }
            catch { File.Delete(file); throw; }
            return file;
        }
        finally
        {
            try { File.Delete(tmp); Directory.Delete(work, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log(ex.Message); }
        }
    }

    internal async Task<EnvironmentStatus> UnpackAsync(string file, Action<string> log, CancellationToken ct)
    {
        var target = Path.Combine(_root, "envs", "offline-" + Guid.NewGuid().ToString("N")[..12]);
        UpdateInstaller.EnsurePlainPath(target);
        if (Path.Exists(target)) throw new IOException(target);
        var invalid = T("离线包不完整或格式无效，请同时复制 ZIP 和对应的 .sha256 文件。",
            "Invalid offline package. Copy both the ZIP and its matching .sha256 file.");
        log(T("正在校验离线包…", "Checking offline package…"));
        using var stream = File.OpenRead(file);
        if (!File.Exists(file + ".sha256") || new FileInfo(file + ".sha256").Length > 128 ||
            !Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(File.ReadAllText(file + ".sha256").Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(invalid);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var free = new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var key = entry.FullName.Replace('\\','/').TrimEnd('/');
            if (key.Split('/').Any(p => p.Length == 0 || p.EndsWith('.') || p.EndsWith(' ') ||
                p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || !paths.Add(key) ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0) throw new InvalidDataException(invalid);
            if ((free -= entry.Length) < 512L * 1024 * 1024)
                throw new IOException(T("磁盘空间不足。", "Not enough disk space."));
        }
        const string script = "Scripts/conda-unpack-script.py";
        if (!paths.Contains("python.exe") || !paths.Contains(script) || !paths.Contains("conda-meta/history"))
            throw new InvalidDataException(invalid);
        Directory.CreateDirectory(target);
        try
        {
            int n = 0;
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (n++ % 2000 == 0) log(T($"解压 {n}/{zip.Entries.Count}", $"Extracting {n}/{zip.Entries.Count}"));
                if (entry.Name.Length == 0) continue;
                var path = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!path.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(invalid);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = entry.Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
                if (output.Length != entry.Length) throw new InvalidDataException(invalid);
            }
            var env = new EnvironmentStatus(_root, "", target, "cpu", "") { IsManaged = false };
            log(T("正在修复环境路径并检测运算能力…", "Relocating and testing the environment…"));
            if (await RunAsync(CreatePythonStartInfo(env, [Path.Combine(target, script)]), log, ct) != 0)
                throw new InvalidDataException(invalid);
            return await VerifyExistingPythonAsync(env.PythonExecutable, log, ct) ??
                throw new InvalidOperationException(T("导入环境未通过检测。", "Imported environment failed verification."));
        }
        catch
        {
            try { Directory.Delete(target, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log(ex.Message); }
            throw;
        }
    }
}
