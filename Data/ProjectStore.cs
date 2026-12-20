using System.IO;
using System.Text.Json;

namespace YoloStudio.Data;

public sealed class ProjectStore(string root)
{
    private readonly string _directory = Path.Combine(root, "projects");

    public static IReadOnlyList<string> CocoKeypointNames { get; } = Array.AsReadOnly(new[]
    {
        "鼻尖", "左眼", "右眼", "左耳", "右耳", "左肩", "右肩", "左肘", "右肘",
        "左腕", "右腕", "左髋", "右髋", "左膝", "右膝", "左踝", "右踝"
    });

    public IReadOnlyList<string> LoadErrors { get; private set; } = [];

    public IReadOnlyList<AnnotationProject> LoadProjects(CancellationToken ct = default)
    {
        var projects = new List<AnnotationProject>();
        var errors = new List<string>();
        LoadErrors = errors;
        if (!Directory.Exists(_directory))
            return projects;

        foreach (string directory in Directory.EnumerateDirectories(_directory))
        {
            ct.ThrowIfCancellationRequested();
            string file = Path.Combine(directory, AnnotationProject.MetadataFile);
            if (!File.Exists(file))
                continue;

            try
            {
                using FileStream stream = File.OpenRead(file);
                AnnotationProject? project = JsonSerializer.Deserialize<AnnotationProject>(stream, AnnotationProject.JsonOptions);
                if (project is null || string.IsNullOrWhiteSpace(project.Name) || !Enum.IsDefined(project.Task))
                    throw new InvalidDataException(T("项目文件中的名称或任务无效。", "The project file contains an invalid name or task."));
                // RespectNullableAnnotations does not validate collection elements.
                if (project.Images.Any(image => image is null || image.Annotations.Any(item => item is null)) ||
                    project.Categories.Any(category => category is null) || project.KeypointNames.Any(name => name is null) ||
                    project.Images.Select(image => image.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != project.Images.Count)
                {
                    throw new InvalidDataException(T("项目文件中的图片或类别列表无效。", "The project file contains an invalid list of images or classes."));
                }

                // Optional display order may contain null entries in an older or edited file.
                // Never pass them to the ranking dictionary or discard the project's labels.
                project.ModelOrder.RemoveAll(string.IsNullOrWhiteSpace);
                project.DirectoryPath = directory;
                foreach (ProjectImage image in project.Images)
                    project.GetImagePath(image);
                projects.Add(project);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                errors.Add(T($"{file}：{error.Message}", $"{file}: {error.Message}"));
            }
        }

        return projects.OrderBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public string? Delete(AnnotationProject project)
    {
        string projectsDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_directory));
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.DirectoryPath));
        if (!string.Equals(Path.GetDirectoryName(directory), projectsDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("只能删除当前工作目录中的项目。", "Only projects in the current workspace can be deleted."));

        for (string? path = directory; path is not null; path = Path.GetDirectoryName(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(T("项目目录经过链接，无法从此处删除。", "The project path contains a link and cannot be deleted here."));
        }

        string metadata = Path.Combine(directory, AnnotationProject.MetadataFile);
        if (!File.Exists(metadata) || (File.GetAttributes(metadata) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(T("找不到可删除的项目文件。", "The project metadata file is missing or is a link."));

        // Move the directory out of the project list before removing files, in case cleanup fails midway.
        string pending = Path.Combine(Path.GetDirectoryName(projectsDirectory)!, $".deleting-project-{Guid.NewGuid():N}");
        Directory.Move(directory, pending);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(pending, recursive: true);
                return null;
            }
            catch (DirectoryNotFoundException) when (!Directory.Exists(pending)) { return null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Windows can remove a junction yet report an error on the first pass.
                if (attempt == 0) continue;
                return T($"项目已从列表移除，但还有文件未能删除。请关闭占用文件的程序后清理以下目录。\n{pending}\n\n{error.Message}",
                    $"The project was removed from the list, but some files could not be deleted. Close any apps using them, then clean up this folder.\n{pending}\n\n{error.Message}");
            }
        }
    }

    public AnnotationProject Create(string name, YoloTask task, IEnumerable<string>? keypointNames = null)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            throw new InvalidOperationException(T("请输入有效的项目名称。", "Enter a valid project name."));
        if (!Enum.IsDefined(task))
            throw new InvalidOperationException(T("请选择有效的标注任务。", "Choose a valid annotation task."));

        string[] keypoints = task == YoloTask.Pose
            ? (keypointNames ?? CocoKeypointNames).Select(point => point.Trim()).ToArray()
            : [];
        if (task == YoloTask.Pose && (keypoints.Length == 0 ||
                keypoints.Any(point => point.Length == 0 || point.Any(char.IsControl)) ||
                keypoints.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keypoints.Length))
            throw new InvalidOperationException(T(
                "关键点模板至少需要一个点名，点名须非空且互不重复。",
                "The keypoint template requires at least one point. Point names must be unique and nonempty."));

        string slug = ProjectDirectoryName.FromDisplayName(name);
        string staging = Path.Combine(root, "temp", $"new-project-{Guid.NewGuid():N}");
        var project = new AnnotationProject
        {
            Name = name,
            Task = task,
            KeypointNames = keypoints,
            DirectoryPath = staging
        };

        Directory.CreateDirectory(_directory);
        try
        {
            project.Save();
            for (int number = 1; ; number++)
            {
                string destination = Path.Combine(_directory, ProjectDirectoryName.WithSuffix(slug, number));
                if (Path.Exists(destination)) continue;
                try
                {
                    // Renaming the completed directory also resolves simultaneous name collisions.
                    Directory.Move(staging, destination);
                    project.DirectoryPath = destination;
                    return project;
                }
                catch (IOException) when (Path.Exists(destination)) { }
            }
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
