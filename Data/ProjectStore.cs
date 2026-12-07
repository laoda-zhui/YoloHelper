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

    public IReadOnlyList<AnnotationProject> LoadProjects()
    {
        var projects = new List<AnnotationProject>();
        var errors = new List<string>();
        LoadErrors = errors;
        if (!Directory.Exists(_directory))
            return projects;

        foreach (string directory in Directory.EnumerateDirectories(_directory))
        {
            string file = Path.Combine(directory, AnnotationProject.MetadataFile);
            if (!File.Exists(file))
                continue;

            try
            {
                using FileStream stream = File.OpenRead(file);
                AnnotationProject? project = JsonSerializer.Deserialize<AnnotationProject>(stream, AnnotationProject.JsonOptions);
                if (project is null || string.IsNullOrWhiteSpace(project.Name) || !Enum.IsDefined(project.Task))
                    throw new InvalidDataException("项目文件中的名称或任务无效。");
                if (project.Images.Any(image => image is null) || project.Categories.Any(category => category is null) ||
                    project.Images.Select(image => image.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != project.Images.Count)
                {
                    throw new InvalidDataException("项目文件中的图片或类别列表无效。");
                }

                project.DirectoryPath = directory;
                foreach (ProjectImage image in project.Images)
                    project.GetImagePath(image);
                projects.Add(project);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                errors.Add($"{file}：{error.Message}");
            }
        }

        return projects.OrderBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public AnnotationProject Create(string name, YoloTask task, IEnumerable<string>? keypointNames = null)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            throw new InvalidOperationException("请输入有效的项目名称。");
        if (!Enum.IsDefined(task))
            throw new InvalidOperationException("请选择有效的标注任务。");

        string[] keypoints = task == YoloTask.Pose
            ? (keypointNames ?? CocoKeypointNames).Select(point => point.Trim()).ToArray()
            : [];
        if (task == YoloTask.Pose && (keypoints.Length == 0 ||
                keypoints.Any(point => point.Length == 0 || point.Any(char.IsControl)) ||
                keypoints.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keypoints.Length))
            throw new InvalidOperationException("关键点模板至少需要一个点名，点名须非空且互不重复。");

        var project = new AnnotationProject
        {
            Name = name,
            Task = task,
            KeypointNames = keypoints,
            DirectoryPath = Path.Combine(_directory, Guid.NewGuid().ToString("N"))
        };
        project.Save();
        return project;
    }
}
