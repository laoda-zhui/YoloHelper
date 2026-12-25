using System.Text.Json;

namespace YoloStudio.Services;

internal sealed class StudioSettings
{
    private static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string SettingsFile = Path.Combine(LocalData, "YoloHelper", "settings.json");
    private static readonly string LegacySettingsFile = Path.Combine(LocalData, "YOLOStudioSettings", "settings.json");

    internal static IEnumerable<string> PreferenceFiles => [SettingsFile, LegacySettingsFile];

    public string Root { get; set; } = "";
    public string? ExistingPython { get; set; }
    public Dictionary<string, int> HistoryRetention { get; set; } = [];
    internal int Days(string root) => HistoryRetention.GetValueOrDefault(root) switch { 7 => 7, 30 => 30, _ => 0 };
    public bool ShareUpdateSuccess { get; set; } = true;
    public int Theme { get; set; }
    public bool Welcomed { get; set; } = true;
    public bool ForceCpu { get; set; }
    public UiLanguage Language { get; set; }
    public HotkeyBinding Screenshot { get; set; } = HotkeyBinding.Default;
    public HotkeyBinding FullScreenScreenshot { get; set; } = HotkeyBinding.FullScreenDefault;

    public static StudioSettings Load()
    {
        foreach (var path in new[] { SettingsFile, LegacySettingsFile })
        {
            try
            {
                if (!File.Exists(path) || JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(path)) is not { } settings)
                    continue;
                settings.HistoryRetention ??= [];
                settings.Screenshot ??= HotkeyBinding.Default;
                settings.FullScreenScreenshot ??= HotkeyBinding.FullScreenDefault;
                return settings;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return new StudioSettings { Welcomed = false };
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        var temporary = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, SettingsFile, overwrite: true);
    }

    public static string DefaultRoot(bool create = true)
    {
        foreach (var path in DefaultRootCandidates())
        {
            if (create ? TryPrepare(path, out _) : Directory.Exists(Path.Combine(path, "projects")) ||
                Directory.Exists(Path.Combine(path, "runs"))) return path;
        }
        return "";
    }

    private static IEnumerable<string> DefaultRootCandidates()
    {
        foreach (var legacy in new[] { @"C:\YOLOStudio", Path.Combine(LocalData, "YOLOStudio") })
        {
            if (Directory.Exists(Path.Combine(legacy, "projects")) ||
                EnvironmentService.WorkspacePrefixes(legacy).Any(path => File.Exists(Path.Combine(path, "python.exe"))))
                yield return legacy;
        }
        yield return @"C:\YoloHelper";
        yield return Path.Combine(LocalData, "YoloHelper");
    }

    public static bool TryPrepare(string path, out string error)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || Path.GetPathRoot(path)?.Length != 3 ||
            path.Skip(3).Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('\\' or '/' or ' ' or '-' or '_' or '.')))
        {
            error = T("环境需要选择本地磁盘的英文目录。请选择不含中文或特殊字符的可写路径。",
                "Choose a writable folder on a local drive with an ASCII path and no special characters.");
            return false;
        }
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (string.Equals(path, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase))
            {
                error = T("请选择磁盘下的一个目录，例如 C:\\YoloHelper。", "Choose a folder on the drive, such as C:\\YoloHelper.");
                return false;
            }
            Directory.CreateDirectory(path);
            using var check = new FileStream(Path.Combine(path, ".yolo-write-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            error = "";
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = T("无法写入此目录，请选择当前账户可写的英文目录。", "The current account cannot write to this folder. Choose a writable ASCII path.");
            return false;
        }
    }
}
