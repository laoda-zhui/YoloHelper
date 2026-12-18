using System.Text.Json;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace YoloStudio.Services;

internal sealed record CloudHost(string Host, int Port, string User)
{
    public string Address => $"{User}@{Host}:{Port}";

    internal static CloudHost Parse(string value)
    {
        var m = Regex.Match(value.Trim(), @"\A(?:ssh[ \t]+)?(?:-p[ \t]*(?<p>[0-9]{1,5})[ \t]+)?(?<u>[a-zA-Z0-9_][\w.-]{0,63})@(?<h>[a-zA-Z0-9][a-zA-Z0-9.-]{0,252}|\[[a-fA-F0-9:]+\])(?:[ \t]+-p[ \t]*(?<p>[0-9]{1,5}))?\z");
        int port = m.Groups["p"].Success ? int.Parse(m.Groups["p"].Value) : 22;
        if (!m.Success || port is < 1 or > 65535 || m.Groups["p"].Captures.Count > 1 ||
            Uri.CheckHostName(m.Groups["h"].Value) == UriHostNameType.Unknown)
            throw new InvalidDataException(T("请只填写 SSH 地址、端口和用户名。", "Enter only the SSH host, port and username."));
        return new(m.Groups["h"].Value.Trim('[',']').ToLowerInvariant(), port, m.Groups["u"].Value);
    }
}

internal sealed record CloudProfile(CloudHost Server, string Fingerprint, string Python, string Root);
internal sealed record CloudFile(long Size, string Hash);
internal sealed record CloudStatus(string Id, string State, int Epoch, string? Log, long Elapsed,
    Dictionary<string, CloudFile>? Files, Dictionary<string,double>? Best, string? Error, string? Gpu);
internal sealed record CloudProbe(string Python, string Device, string Name, string Torch, string Ultralytics, CloudChecks Checks)
{
    internal string? Issue(string family) => Device == "cpu" ? T("没有通过检测的 GPU，可仅上传。","No verified GPU. Upload only is available.")
        : Checks.Gpu?.TryGetValue(family, out var error) == true && error == "" ? null :
          T($"{family} 未通过显卡运算检测。", $"{family} failed GPU checks.");
}
internal sealed record CloudChecks(Dictionary<string,string>? Gpu);

internal sealed class CloudConnection : IDisposable
{
    private readonly SshClient ssh;
    private readonly PrivateKeyFile? key;
    private readonly SftpClient sftp;
    internal CloudProfile Profile { get; private set; }
    internal long Free { get; private set; }
    internal CloudProbe? Probe { get; private set; }
    internal string[] Interpreters { get; private set; } = [];
    internal bool Connected => ssh.IsConnected && sftp.IsConnected;
    private string? presented;
    private bool changed;
    private static readonly Lazy<string> Source = new(() =>
    {
        using var stream = typeof(CloudConnection).Assembly.GetManifestResourceStream("YoloHelper.cloud.py")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    internal static string Worker => Source.Value;
    private static string Quote(string token) => "'" + token.Replace("'", "'\"'\"'") + "'";

    private CloudConnection(CloudProfile profile, string password, string? keyPath)
    {
        Profile = profile;
        var host = profile.Server;
        if (keyPath != null) key = new PrivateKeyFile(keyPath, password.Length == 0 ? null : password);
        ConnectionInfo Options() => new(host.Host, host.Port, host.User, key == null
            ? new PasswordAuthenticationMethod(host.User, password)
            : new PrivateKeyAuthenticationMethod(host.User, key)) { Timeout = TimeSpan.FromSeconds(20) };
        ssh = new(Options());
        sftp = new(Options()) { OperationTimeout = TimeSpan.FromSeconds(45) };
        ssh.HostKeyReceived += Verify;
        sftp.HostKeyReceived += Verify;
    }

    private void Verify(object? sender, HostKeyEventArgs e)
    {
        e.CanTrust = false;
        presented = e.HostKeyName + " SHA256:" + e.FingerPrintSHA256;
        changed = Profile.Fingerprint.Length > 0 && Profile.Fingerprint != presented;
        e.CanTrust = Profile.Fingerprint == presented;
    }

    internal static async Task<CloudConnection> Connect(CloudProfile profile, string password, string? keyPath,
        Func<string,bool> confirm, CancellationToken ct)
    {
        CloudConnection? link = null;
        try
        {
            link = new(profile, password, keyPath);
            if (profile.Fingerprint.Length == 0)
            {
                // End the handshake before authentication. Prompt on the UI thread, then pin both connections.
                try { await link.ssh.ConnectAsync(ct); }
                catch (SshException) when (link.presented != null) { }
                ct.ThrowIfCancellationRequested();
                var fingerprint = link.presented ?? throw new InvalidDataException();
                link.Dispose();
                link = null;
                if (!confirm(fingerprint)) throw new OperationCanceledException();
                link = new(profile with { Fingerprint = fingerprint }, password, keyPath);
            }
            await link.ssh.ConnectAsync(ct);
            await link.sftp.ConnectAsync(ct);
            await link.Discover(ct);
            return link;
        }
        catch (Exception e)
        {
            link?.Dispose();
            if (e is OperationCanceledException) throw;
            throw new IOException(link?.changed == true
                ? T("主机指纹已变，连接已阻止。请通过平台核实身份后再重置信任。","Host key changed. Connection blocked. Verify identity with your provider before resetting trust.")
                : e is SshAuthenticationException || link == null
                ? T("登录失败，请检查用户名、密码或私钥。","Login failed. Check your username, password or key.")
                : T("连接失败，请检查实例、SSH 地址、SFTP 和 Linux 环境。","Connection failed. Check the instance, SSH address, SFTP and Linux environment."));
        }
    }

    private async Task<string> Exec(string command, CancellationToken ct, int seconds = 120)
    {
        using var cmd = ssh.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(seconds);
        await cmd.ExecuteAsync(ct).ConfigureAwait(false);
        if (cmd.ExitStatus != 0)
            throw new IOException(T("远程操作失败，请核对 Python、目录权限和服务器空间。","Remote operation failed. Check Python, folder permissions and disk space."));
        return cmd.Result;
    }

    private async Task Discover(CancellationToken ct)
    {
        const string discover = """
            test "$(uname -s)" = Linux || exit 1
            base="$HOME"
            if test -d /root/autodl-tmp && test -w /root/autodl-tmp; then base=/root/autodl-tmp; fi
            printf 'ROOT=%s/YoloHelper\n' "$base"
            for p in "$HOME"/miniconda3/bin/python "$HOME"/miniconda3/envs/*/bin/python "$HOME"/anaconda3/envs/*/bin/python /opt/conda/bin/python /opt/conda/envs/*/bin/python "$(command -v python3)" "$(command -v python)"; do
              if test -f "$p" && test -x "$p"; then printf 'PY=%s\n' "$p"; fi
            done
            """;
        var lines = (await Exec(discover.Replace("\r",""),ct)).Split('\n',StringSplitOptions.TrimEntries);
        Interpreters = lines.Where(l => l.StartsWith("PY=/")).Select(l => l[3..]).Distinct().ToArray();
        Profile = Profile with {
            Python = Profile.Python == "" ? Interpreters.FirstOrDefault() ?? "" : Profile.Python,
            Root = Profile.Root == "" ? lines.First(l => l.StartsWith("ROOT=/"))[5..] : Profile.Root
        };
    }

    private async Task<JsonElement> Call(string action, CancellationToken ct, params string[] args)
    {
        var tokens = new[] { Profile.Python, "-I", "-c", Worker, action, Profile.Root }.Concat(args);
        var output = await Exec("umask 077; " + string.Join(" ", tokens.Select(Quote)), ct,
            action == "install" ? 660 : action == "prepare" ? 1800 : 60);
        const string prefix = "YOLOHELPER_JOB=";
        var line = output.Split('\n').LastOrDefault(x => x.StartsWith(prefix)) ?? throw new InvalidDataException();
        var result = JsonSerializer.Deserialize<JsonElement>(line[prefix.Length..]);
        if (result.TryGetProperty("Problem",out var problem))
            throw new IOException(problem.GetString() switch
            {
                "disk" => T("服务器剩余空间不足。","Insufficient server space."),
                "FileNotFoundError" => T("找不到任务或依赖，请核对实例和工作目录。","Task or dependency missing. Check the instance and workspace."),
                "PermissionError" => T("请选择可写且不经过链接的绝对路径。","Choose a writable absolute path without links."),
                _ => T("服务器未完成操作，请检查环境、目录及文件完整性。","Server operation failed. Check the environment, directory and file integrity.")
            });
        return result;
    }

    internal async Task Inspect(string python, string root, CancellationToken ct)
    {
        root = root.TrimEnd('/');
        if (new[]{python, root}.Any(s => !s.StartsWith('/') || s.Any(char.IsControl) || s.Split('/').Contains("..")))
            throw new InvalidDataException(T("请填写 Linux 绝对路径。","Use absolute Linux paths."));
        Profile = Profile with { Python=python, Root=root };
        Probe = null;
        Free = (await Call("inspect",ct)).GetProperty("Free").GetInt64();
    }

    internal async Task Check(CancellationToken ct)
    {
        Probe = null;
        const string wrapper = """
            import tempfile, os, sys
            with tempfile.TemporaryDirectory() as tmp:
                os.environ.update(YOLO_CONFIG_DIR=tmp, MPLCONFIGDIR=tmp, YOLO_OFFLINE='true', YOLO_AUTOINSTALL='false', ULTRALYTICS_SAFE_LOAD='1')
                script=sys.argv.pop(1)
                exec(script)
            """;
        var args = new[]{ Profile.Python,"-I","-S","-c",wrapper,EnvironmentService.ProbeScript,"external",
            EnvironmentService.UltralyticsVersion }.Concat(ModelWeights.Families);
        const string prefix = "YOLOSTUDIO_PROBE=";
        var output = await Exec("cd / && " + string.Join(" ", args.Select(Quote)), ct, 240);
        var json = output.Split('\n').Last(l=>l.StartsWith(prefix))[prefix.Length..];
        Probe = JsonSerializer.Deserialize<CloudProbe>(json) ?? throw new InvalidDataException();
    }

    internal async Task<string> Install(CancellationToken ct) =>
        (await Call("install",ct,EnvironmentService.UltralyticsVersion)).GetProperty("Python").GetString()!;

    internal async Task<CloudStatus> Job(CloudJob job,string action,CancellationToken ct,params string[] extra)
    {
        if (!job.Matches(Profile)) throw new InvalidOperationException(T("请连接原服务器和工作目录。","Connect to the original server and workspace."));
        var status = (await Call(action,ct,[job.Id,..extra])).Deserialize<CloudStatus>();
        return status?.Id == job.Id ? status : throw new InvalidDataException();
    }

    internal async Task Upload(CloudJob job, string archive, Action<long> progress, CancellationToken ct)
    {
        await Job(job,"create",ct);
        await using var file = File.OpenRead(archive);
        await sftp.UploadFileAsync(file, job.Remote + "/input.zip",false,
            new Transfer<UploadFileProgressReport>(p => progress((long)p.TotalBytesUploaded)),ct);
    }

    private sealed class Transfer<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    internal async Task Download(CloudJob job, string name, string path, long limit, CancellationToken ct)
    {
        if (!job.Matches(Profile)) throw new InvalidOperationException();
        var src = job.Remote + "/" + name;
        var attr = await sftp.GetAttributesAsync(src, ct);
        if (!attr.IsRegularFile || attr.Size <= 0 || attr.Size > limit) throw new InvalidDataException();
        await using var target = File.Create(path);
        await using var file = await sftp.OpenAsync(src, FileMode.Open, FileAccess.Read, ct);
        var buffer = new byte[65536];
        while (await file.ReadAsync(buffer,ct) is int read && read > 0)
        {
            if (target.Position + read > limit) throw new InvalidDataException();
            await target.WriteAsync(buffer.AsMemory(0,read),ct);
        }
    }

    public void Dispose()
    {
        ssh.Dispose();
        sftp.Dispose();
        key?.Dispose();
    }
}
