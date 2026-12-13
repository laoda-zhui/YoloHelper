namespace YoloStudio.Services;

internal sealed record EnvironmentIssue(string Python, bool Managed, string Title, string Details, bool Update = false)
{
    internal string Action => !Managed ? T("部署兼容环境", "Set up compatible environment")
        : Update ? T("更新环境", "Update environment") : T("修复环境", "Repair environment");
}

public sealed partial class EnvironmentService
{
    internal EnvironmentIssue? Issue { get; private set; }
    internal string ManagedPrefix => _prefix;
    internal sealed record PackageVersions(string Python, string Torch, string Vision, string Ultralytics);

    internal async Task<bool> CanEnableCudaAsync(Action<string> log, CancellationToken ct) =>
        (await GetWheelCandidatesAsync(log, ct)).Any(w => w.Cuda.Length > 0);

    private static EnvironmentIssue FailedCheck(string python, bool managed) =>
        new(python, managed, T("环境需要修复", "Environment needs repair"),
            File.Exists(python) ? T("组件加载或运算验证失败，请查看部署日志。", "A component or operator check failed. See the setup log.")
                : T("安装未完成或 Python 已丢失，可继续修复。", "Setup is incomplete or Python is missing. Resume setup to repair it."));

    private void RecordVersions(EnvironmentStatus status, PackageVersions v, Action<string> log)
    {
        var issue = Diagnose(status, v);
        if (issue is null) return;
        log($"{issue.Title} · {issue.Details}");
        if (Issue is null || status.IsManaged) Issue = issue;
    }

    internal static EnvironmentIssue? Diagnose(EnvironmentStatus status, PackageVersions v)
    {
        var changes = new List<string>();
        bool update = false;
        bool managed = status.IsManaged;
        void Check(string name, string installed, string minimum, string? pinned = null)
        {
            if (installed.Length == 0)
            {
                changes.Add($"{name} · {T("未安装", "missing")}");
                return;
            }
            var number = installed.Split('+')[0];
            if (!Version.TryParse(number, out var actual)) return;
            bool old = actual < Version.Parse(minimum);
            if (!old && (pinned is null || number == pinned)) return;
            changes.Add($"{name} {installed} → {pinned ?? minimum + "+"}");
            update |= old;
        }

        var python = Version.TryParse(v.Python, out var py) ? py.ToString(2) : v.Python;
        Check("Python", python, managed ? "3.11" : "3.10", managed ? "3.11" : null);
        if (py is null || py >= new Version(3, 8))
        {
            var wheel = managed ? SupportedWheels.FirstOrDefault(w => v.Torch.EndsWith("+" + w.Tag, StringComparison.Ordinal)) : null;
            Check("PyTorch", v.Torch, wheel?.Torch ?? "2.6", wheel?.Torch);
            Check("torchvision", v.Vision, wheel?.Vision ?? "0.21", wheel?.Vision);
            Check("Ultralytics", v.Ultralytics, UltralyticsVersion, managed ? UltralyticsVersion : null);
        }
        if (changes.Count == 0) return null;
        return new(status.PythonExecutable, managed, update ? T("环境版本过旧", "Environment update needed")
            : T("环境需要修复", "Environment needs repair"), string.Join("  ·  ", changes), update);
    }
}
