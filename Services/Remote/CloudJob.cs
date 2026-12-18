using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using YoloStudio.Data;

namespace YoloStudio.Services;

internal sealed record CloudJob(string Id, CloudProfile Profile, string Project, string Folder, Guid ProjectId,
    TrainingConfig Config, string WeightHash, long Size, string ArchiveHash)
{
    [JsonIgnore] internal string Remote => $"{Profile.Root}/jobs/{Id}";
    [JsonIgnore] internal string Model => Config.Imported ? T("自定义权重","Custom weights") : Config.Family + Config.Size;
    [JsonIgnore] internal string Snapshot => Path.Combine(Directory.GetParent(Folder)!.Parent!.FullName, ".cloud", Id);
    [JsonIgnore] internal string Archive => Path.Combine(Snapshot, "input.zip");
    [JsonIgnore] internal string Destination => Path.Combine(Folder,"runs","cloud-" + Id);
    [JsonIgnore] internal bool Imported => File.Exists(Path.Combine(Destination,"history.json"));
    internal bool Matches(CloudProfile profile) => Profile.Server == profile.Server && Profile.Fingerprint == profile.Fingerprint &&
        Profile.Root == profile.Root && Guid.TryParseExact(Id,"N",out _);

    private static string Store => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YoloHelper","cloud");
    internal static void Save<T>(string name,T item)
    {
        Directory.CreateDirectory(Store);
        var path = Path.Combine(Store, name+".json");
        File.WriteAllText(path+".tmp", JsonSerializer.Serialize(item));
        File.Move(path+".tmp",path,true);
    }
    internal static T? Load<T>(string name) where T:class
    {
        var path=Path.Combine(Store,name+".json");
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
    }

    internal static string Hash(string path, CancellationToken ct)
    {
        using var stream = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int n;
        while ((n = stream.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer,0,n);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static (CloudJob Job, DatasetExport Data, string[] Files) Prepare(AnnotationProject project, TrainingConfig config,
        CloudProfile profile, string weight, CancellationToken ct)
    {
        if (project.Task != YoloTask.Detect || project.ProjectId == Guid.Empty) throw new InvalidDataException();
        var id = Guid.NewGuid().ToString("N");
        var job = new CloudJob(id,profile,project.Name,project.DirectoryPath,project.ProjectId,config,"",0,"");
        var dir = job.Snapshot;
        UpdateInstaller.EnsurePlainPath(dir);
        if (Directory.Exists(dir)) throw new IOException();
        Directory.CreateDirectory(dir);
        try
        {
            var data = DatasetExporter.Export(project,Path.Combine(dir,"dataset"),ct);
            TrainingConfig.Save(dir,config);
            var files = Directory.GetFiles(Path.Combine(dir,"dataset"),"*",SearchOption.AllDirectories)
                .ToDictionary(f=>Path.GetRelativePath(dir,f).Replace('\\','/'));
            string name = config.Imported ? "custom.pt" : Path.GetFileName(weight);
            files["weights/"+name] = weight;
            foreach (var script in new[]{"runner.py","auto_annotation.py"})
                files[script] = Path.Combine(AppContext.BaseDirectory,"Worker",script);
            var worker = Path.Combine(dir,"cloud.py");
            File.WriteAllText(worker,CloudConnection.Worker);
            files["cloud.py"]=worker;
            var args = new List<string>{"--size",config.Size,"--epochs",config.Epochs.ToString(),
                "--imgsz",config.ImageSize.ToString(),"--batch",config.Batch.ToString(),
                "--optimizer",config.Optimizer,"--lr",config.LearningRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--patience",config.Patience.ToString()};
            if (config.Augmentation.Options is { } options) args.AddRange(["--augmentation",JsonSerializer.Serialize(options)]);
            var inputs = new Dictionary<string,string>();
            long total = 0;
            using (var zip = ZipFile.Open(job.Archive,ZipArchiveMode.Create))
            {
                foreach (var (key,path) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    using var source=File.OpenRead(path);
                    inputs[key]=Hash(path,ct);
                    total += source.Length;
                    using var output=zip.CreateEntry(key, CompressionLevel.NoCompression).Open();
                    source.CopyToAsync(output,ct).GetAwaiter().GetResult();
                }
                var hash = inputs["weights/"+name];
                if (!config.Imported && !ModelWeights.Expected(name).Equals(hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                job = job with { WeightHash=hash };
                var manifest = JsonSerializer.SerializeToUtf8Bytes(new { Id=id, Weight=name, Hash=hash, Inputs=inputs,
                    Language=IsChinese?"zh":"en", config.Imported, Arguments=args, Protocol=1 });
                using var stream=zip.CreateEntry("job.json").Open();
                stream.Write(manifest);
                total += manifest.Length;
            }
            File.Delete(worker);
            return (job with { Size=total, ArchiveHash=Hash(job.Archive,ct) },data,[..files.Keys,"job.json"]);
        }
        catch
        {
            Directory.Delete(dir,true);
            throw;
        }
    }

    internal bool OwnsProject()
    {
        if (!File.Exists(Path.Combine(Folder,"project.json"))) return false;
        UpdateInstaller.EnsurePlainPath(Folder);
        using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Folder,"project.json")));
        return ProjectId != Guid.Empty && doc.RootElement.TryGetProperty("projectId",out var id) && id.GetGuid()==ProjectId;
    }

    internal async Task Import(CloudConnection connection,CloudStatus status,CancellationToken ct,string? alternate=null)
    {
        if (status.State!="completed" || status.Id!=Id || status.Files == null || !Matches(connection.Profile))
            throw new InvalidDataException();
        var target = alternate == null ? Destination : Path.Combine(alternate,"cloud-"+Id);
        UpdateInstaller.EnsurePlainPath(target);
        if (alternate == null && !OwnsProject()) throw new InvalidDataException();
        if (File.Exists(Path.Combine(target,"history.json")) && File.Exists(Path.Combine(target,"trained","weights","best.pt"))) return;
        if (Directory.Exists(target)) throw new IOException(T("结果目录已存在，已取消覆盖。","Result directory already exists. Overwrite canceled."));
        var stage=Path.Combine(Snapshot,"download");
        if (alternate!=null && (Path.GetFullPath(target).StartsWith(Snapshot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
            Path.GetPathRoot(target)!=Path.GetPathRoot(Snapshot))) throw new InvalidDataException();
        UpdateInstaller.EnsurePlainPath(stage);
        Directory.CreateDirectory(Path.Combine(stage,"trained","weights"));
        foreach (var name in new[]{"trained/weights/best.pt","trained/results.csv","trained/args.yaml","train.log","trained/weights/last.pt"})
        {
            if (!status.Files.TryGetValue(name,out var file))
            {
                if (name.EndsWith("last.pt")) continue;
                throw new InvalidDataException();
            }
            if (file.Size<=0 || file.Size > (name.EndsWith(".pt") ? 4L<<30 : 128L<<20)) throw new InvalidDataException();
            var path=Path.Combine(stage,name);
            UpdateInstaller.EnsurePlainPath(path);
            await connection.Download(this,name,path,file.Size,ct).ConfigureAwait(false);
            if (new FileInfo(path).Length!=file.Size || Hash(path,ct)!=file.Hash)
                throw new InvalidDataException(T("结果校验失败，请重新下载。","Verification failed. Download results again."));
        }
        if (TrainingMetrics.ReadLive(Path.Combine(stage,"trained")) == null) throw new InvalidDataException();
        ct.ThrowIfCancellationRequested();
        if (alternate == null && !OwnsProject()) throw new InvalidDataException();
        var run = new TrainingRun(Project,YoloTask.Detect,Config.Imported?"custom":Config.Size,DateTimeOffset.Now,
            "Cloud GPU",Path.Combine(target,"trained","weights","best.pt"),target)
            { Family=Config.Imported?"custom":Config.Family,CompletedEpochs=status.Epoch,BestCheckpointMetrics=status.Best };
        TrainingConfig.Save(stage,Config);
        var data=Path.Combine(Snapshot,"dataset");
        if (Directory.Exists(data)) Directory.Move(data,Path.Combine(stage,"dataset"));
        // A completed model can still be recovered if the local snapshot was lost.
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(Path.Combine(stage,"history.json"),JsonSerializer.Serialize(run));
        Directory.Move(stage,target);
    }
}
