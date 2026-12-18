using System.Globalization;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal static partial class UninstallProjects
{
    internal const string Argument = "--uninstall-projects";
    private static string Title => T("卸载 YoloHelper", "Uninstall YoloHelper");

    internal static void ShowAppRunning() => MessageDialog.ShowNotice(null, Title,
        T("请退出正在运行的 YoloHelper 后，再开始卸载。", "Close the running YoloHelper window before uninstalling."), warning: true);

    internal static async Task<int> RunAsync(StudioSettings settings)
    {
        if (UpdateInstaller.IsApplicationRunning(Path.Combine(AppContext.BaseDirectory, "YoloHelper.exe"), Environment.ProcessId))
        {
            ShowAppRunning();
            return 1;
        }

        var root = string.IsNullOrWhiteSpace(settings.Root) ? StudioSettings.DefaultRoot(create: false) : settings.Root;
        try
        {
            if (root.Length == 0) return 0;
            var plan = await Task.Run(() => ReadPlan(root));
            if (plan.Projects.Count == 0 && plan.LegacyRuns.Count == 0) return 0;

            if (!MessageDialog.Confirm(null, Title, T(
                $"将永久删除以下工作目录中的 {plan.Projects.Count} 个项目和 {plan.LegacyRuns.Count} 条旧版训练记录：\n{plan.Root}\n\n包括项目图片、标注、导入的数据集、训练数据集副本、模型和训练报告。删除后无法撤回。",
                $"Permanently delete {plan.Projects.Count} projects and {plan.LegacyRuns.Count} legacy training runs from:\n{plan.Root}\n\nThis includes project images, annotations, imported datasets, training dataset copies, models, and reports. This cannot be undone."),
                T("永久删除并卸载", "Delete projects and uninstall"))) return 2;

            await Task.Run(plan.Delete);
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            MessageDialog.ShowNotice(null, Title, T(
                $"项目清理未完成，已停止卸载。\n{root}\n\n{error.Message}",
                $"Project cleanup did not finish. Uninstall was stopped.\n{root}\n\n{error.Message}"), warning: true);
            return 1;
        }
    }

    internal static CleanupPlan ReadPlan(string root)
    {
        if (!Path.IsPathFullyQualified(root) || Path.GetPathRoot(root)?.Length != 3)
            throw new InvalidOperationException(T("工作目录需要位于本机磁盘。", "The workspace must be on a local drive."));
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (root.Length <= 3)
            throw new InvalidOperationException(T("不能将磁盘根目录作为工作目录删除。", "A drive root cannot be used for project cleanup."));

        string projectsDirectory = Path.Combine(root, "projects");
        string runsDirectory = Path.Combine(root, "runs");
        EnsureSafePath(projectsDirectory);
        EnsureSafePath(runsDirectory);
        if (Directory.Exists(projectsDirectory))
        {
            foreach (string directory in Directory.EnumerateDirectories(projectsDirectory))
            {
                string metadata = Path.Combine(directory, AnnotationProject.MetadataFile);
                if (File.Exists(metadata)) EnsureSafePath(directory, metadata);
            }
        }
        var store = new ProjectStore(root);
        var projects = store.LoadProjects();
        if (store.LoadErrors.Count > 0) throw new InvalidDataException(store.LoadErrors[0]);

        var runs = new List<string>();
        if (Directory.Exists(runsDirectory))
        {
            foreach (string directory in Directory.EnumerateDirectories(runsDirectory))
            {
                string name = Path.GetFileName(directory);
                if (name.Length != 48 || !DateTime.TryParseExact(name[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _) || name[15] != '-' || !Guid.TryParseExact(name[16..], "N", out _)) continue;

                var marker = Path.Combine(directory, "history.json");
                if (!File.Exists(marker)) marker = Path.Combine(directory, "dataset", "data.yaml");
                if (File.Exists(marker))
                {
                    EnsureSafePath(directory, marker);
                    runs.Add(directory);
                }
            }
        }

        return new CleanupPlan(root, projects, runs);
    }

    private static void EnsureSafePath(string path, string? marker = null)
    {
        try { UpdateInstaller.EnsurePlainPath(marker ?? path); }
        catch (InvalidDataException)
        {
            throw new InvalidDataException(T($"项目路径经过链接，无法清理。\n{path}", $"A project path contains a link and cannot be cleaned up.\n{path}"));
        }
        if (AppContext.BaseDirectory.StartsWith(Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T($"项目目录内包含正在运行的程序。\n{path}", $"A project folder contains the running application.\n{path}"));
    }

    internal sealed record CleanupPlan(string Root, IReadOnlyList<AnnotationProject> Projects, IReadOnlyList<string> LegacyRuns)
    {
        internal void Delete()
        {
            var store = new ProjectStore(Root);
            foreach (var project in Projects)
            {
                if (store.Delete(project) is { } warning) throw new IOException(warning);
            }
            foreach (string path in LegacyRuns)
            {
                EnsureSafePath(path);
                Directory.Delete(path, recursive: true);
            }
        }
    }
}
