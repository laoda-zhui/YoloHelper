using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private CloudConnection? link;
    private CloudJob? cloudJob;
    private CloudStatus? remote;
    private CancellationTokenSource? watching;
    private bool cloudStopRequested, importing, badIndex;
    private bool IsCloud => CloudMode?.IsChecked==true;
    private bool WatchingCloud => watching!=null;
    private bool CanSubmitCloud => !badIndex && !closeAfterOperation && operation==null && !WatchingCloud &&
        cloudJob==null && project?.Task==YoloTask.Detect;
    private static string Billing => T("实例可能仍在计费，请到云平台控制台确认。","The instance may still be billed. Check your provider console.");
    private static Visibility VisibleWhen(bool value)=>value?Visibility.Visible:Visibility.Collapsed;

    private void RestoreCloud()
    {
        try
        {
            cloudJob=CloudJob.Load<CloudJob>("active");
            if (cloudJob is {} job && (!Guid.TryParseExact(job.Id,"N",out _) || job.ProjectId==Guid.Empty ||
                !Path.IsPathFullyQualified(job.Folder) || Directory.GetParent(job.Folder)?.Name!="projects" ||
                job.Profile?.Server==null || string.IsNullOrWhiteSpace(job.Profile.Fingerprint) || job.Config==null))
                throw new InvalidDataException();
        }
        catch { cloudJob=null; badIndex=true; }
    }

    private void RefreshCloud()
    {
        CloudShortcut.Visibility=VisibleWhen(environment==null);
        if (importing)
        {
            DeleteManagedProjectButton.IsEnabled=false;
            ChooseDirectory.IsEnabled=false;
        }
        CloudShortcut.IsEnabled=operation==null && !WatchingCloud;
        TrainLocation.IsEnabled=operation==null && !WatchingCloud;
        TrainLocation.Visibility=VisibleWhen(activity!=Activity.Train);
        TrainSetupHeading.Visibility=VisibleWhen(activity==Activity.Train);
        CloudPending.Visibility=VisibleWhen(activity!=Activity.Train && !IsCloud && cloudJob!=null);
        CloudMode.ToolTip=CloudPending.Visibility==Visibility.Visible ? CloudPending.ToolTip : null;
        CloudPanel.Visibility=VisibleWhen(IsCloud);
        var connected=link?.Connected==true;
        var primary=(Style)FindResource("PrimaryButton");
        var secondary=(Style)FindResource(typeof(Button));
        TrainButton.Style=IsCloud && !connected ? secondary : primary;
        UploadOnly.Visibility=VisibleWhen(IsCloud && cloudJob==null);
        TrainButton.Visibility=VisibleWhen(!IsCloud || cloudJob==null);
        TrainButton.Content=IsCloud?T("开始云端训练","Start cloud training"):T("开始训练","Start training");
        StopTrain.Content=activity==Activity.Cloud ? T("取消传输","Cancel transfer"):T("停止","Stop");
        StopTrain.Visibility=VisibleWhen(!IsCloud || operation!=null);
        if (!IsCloud)
        {
            if (activity!=Activity.Train) TrainSetup.Visibility=SetupActions.Visibility=Visibility.Visible;
            ResumeTrainingButton.Visibility=VisibleWhen(interrupted.Count>0);
            return;
        }
        var available=operation==null && !WatchingCloud;
        SetupActions.Visibility=TrainSetup.Visibility=VisibleWhen(cloudJob==null);
        TrainSetup.IsEnabled=activity is not (Activity.Cloud or Activity.Weights);
        ExportOnnxButton.IsEnabled &= !WatchingCloud;
        ResumeTrainingButton.Visibility=Visibility.Collapsed;
        TrainButton.IsEnabled=UploadOnly.IsEnabled=CanSubmitCloud;
        TrainButton.ToolTip=UploadOnly.ToolTip=T("仅支持矩形框检测。确认前不会上传数据。","Detection only. No training data is sent before confirmation.");
        StopTrain.IsEnabled=activity is Activity.Cloud or Activity.Weights or Activity.ExportOnnx;
        CloudConnect.IsEnabled=available;
        CloudConnect.Style=connected ? secondary : primary;
        CloudConnect.Visibility=VisibleWhen(!WatchingCloud);
        CloudConnectLabel.Text=connected ? T("管理服务器","Server settings") : T("连接服务器","Connect to server");
        CloudConnectArrow.Visibility=VisibleWhen(!connected);
        CloudHeading.Text=connected ? T("服务器已连接","Server connected") : T("尚未连接服务器","Server not connected");
        CloudSync.Style=connected ? primary : secondary;
        JobButtons.Visibility=VisibleWhen(cloudJob!=null || connected);
        CloudDetach.Visibility=VisibleWhen(link!=null);
        CloudDetach.IsEnabled=operation==null;
        CloudSync.Visibility=VisibleWhen(cloudJob!=null && !WatchingCloud);
        CloudSync.IsEnabled=available;
        CloudSync.Content=remote?.State switch {
            "ready"=>T("开始已上传任务","Start uploaded job"),"completed"=>T("取回结果","Download results"),
            _=>T("找回任务","Recover job")};
        CloudStop.Visibility=VisibleWhen(WatchingCloud && !importing && remote?.State is "running" or "starting");
        CloudStop.IsEnabled=!cloudStopRequested;
        CloudClean.Visibility=VisibleWhen(available && connected && remote?.State is "completed" or "stopped" or "failed" or "ready" or "incomplete");
        CloudArchive.Visibility=VisibleWhen(cloudJob!=null && available);
        var summary=connected?link!.Profile.Server.Address+" · "+(link.Probe?.Name??T("已连接","Connected"))+
            $" · {link.Free/1073741824d:F1} GiB "+T("可用","free"):T("粘贴 AutoDL 或其他 Linux 服务器的 SSH 登录指令，无需本机 Python。","Use SSH with AutoDL or another Linux host. No local Python needed.");
        if (cloudJob is { } job)
            summary=$"{job.Project} · {job.Model} · {job.Profile.Server.Address} · {job.Id[..8]}\n"+
                (remote==null?T("状态未知，重新连接后找回任务。","Status unknown. Reconnect to recover.") : StateLabel(remote.State))+"  "+Billing;
        else if (project!=null && project.Task!=YoloTask.Detect)
            summary=T("云端训练目前仅支持矩形框检测，请切换项目。","Cloud training currently supports detection projects only.");
        if(badIndex) summary=T("云端任务记录损坏，请检查本机配置。","Cloud job record is damaged. Check local settings.");
        CloudSummary.Text=summary;
    }

    private static string StateLabel(string state) => state switch {
        "ready"=>T("上传完成，等待启动。","Uploaded. Ready to start."),
        "starting"=>T("正在启动训练…","Starting training…"),
        "running"=>T("训练中","Training"),
        "stopping"=>T("正在停止…","Stopping…"),
        "stopped"=>T("训练已停止。","Training stopped."),
        "failed"=>T("训练失败，请查看日志。","Training failed. Check the log."),
        "completed"=>T("训练已完成。","Training complete."),
        "incomplete"=>T("上传未完成，清理后可重新提交。","Upload incomplete. Clean up and resubmit."),
        _=>T("状态未知，请检查服务器。","Status unknown. Check the server.") };

    private void TrainLocation_Changed(object sender,RoutedEventArgs e)
    {
        if (!ready) return;
        ResetTrainingView();
        RefreshAdvanced();
        RefreshControls();
    }
    private void CloudShortcut_Click(object sender,RoutedEventArgs e){CloudMode.IsChecked=true;Navigate("train");}
    private void CloudConnect_Click(object sender,RoutedEventArgs e)=>ConnectServer();
    private bool ConnectServer()
    {
        try
        {
            var dialog=new CloudServerDialog(cloudJob){Owner=this};
            if(dialog.ShowDialog()!=true) return false;
            DisconnectCloud();
            link=dialog.Link;
            RefreshCloud();
            return true;
        }
        catch {ShowError(T("请检查服务器配置。","Check the server profile."));return false;}
    }

    private async void UploadOnly_Click(object sender,RoutedEventArgs e)=>await StartCheckedTrainingAsync(false,true);

    private async Task SubmitCloud(AnnotationProject selected,TrainingConfig config,bool only)
    {
        if(!CanSubmitCloud || (link?.Connected!=true && !ConnectServer())) return;
        var server=link!;
        var initial=initialWeight;
        var weights=SelectedWeights;
        await DoAsync(Activity.Cloud, async ct=>
        {
            ResetTrainingView();
            TrainProgress.Maximum=100;
            try
            {
                if(!only && server.Probe==null)
                {
                    TrainDetails.Text=T("正在核对远程 GPU 和模型…","Checking remote GPU and model…");
                    await server.Check(ct);
                }
                if(!only && server.Probe?.Issue(config.Family) is {} conflict) {ShowError(conflict);return;}
                string? path=initial;
                if(path==null && weights!=null)
                {
                    path=await weights.FindAsync(ct);
                    if(path==null)
                    {
                        if(!MessageDialog.Confirm(this,T("准备初始权重","Prepare weights"),weights.Filename+"\n"+
                            T("先在本机下载并校验权重，确认后才会上传。","Download and verify locally. Upload requires separate confirmation."),
                            T("下载","Download"))) return;
                        path=await weights.InstallAsync(LogTrain,new Progress<int?>(v=>{if(operation?.Token==ct)TrainProgress.Value=v??0;}),ct);
                    }
                }
                if(path==null) throw new InvalidDataException();
                if(selected.ProjectId==Guid.Empty)
                {
                    selected.ProjectId=Guid.NewGuid();
                    try {selected.Save();} catch {selected.ProjectId=Guid.Empty;throw;}
                }
                TrainDetails.Text=T("正在生成训练快照…","Preparing snapshot…");
                var (job,data,files)=await Task.Run(()=>CloudJob.Prepare(selected,config,server.Profile,path,ct),ct);
                try
                {
                    var length=new FileInfo(job.Archive).Length;
                    if(server.Free<length+job.Size+(512L<<20)) {ShowError(T("服务器空间不足，请更换工作目录。","Not enough space. Choose another workspace."));return;}
                    ct.ThrowIfCancellationRequested();
                    if(!ConfirmUpload(job,data,files,length,only)) return;
                    CloudJob.Save("active",job);
                    cloudJob=job;
                    RefreshCloud();
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    long previous=-200;
                    await server.Upload(job,job.Archive,bytes=>{
                        long now=clock.ElapsedMilliseconds;
                        if(now-previous<200 && bytes<length) return;
                        previous=now;
                        _=Dispatcher.InvokeAsync(()=>{
                            if(operation?.Token!=ct)return;
                            TrainProgress.Value=100d*bytes/length;
                            TrainDetails.Text=T("正在上传","Uploading")+$" · {bytes/1048576d:F1}/{length/1048576d:F1} MiB · {bytes/1048576d/Math.Max(.1,now/1000d):F1} MiB/s";
                        });
                    },ct);
                    TrainDetails.Text=T("正在校验数据…","Verifying data…");
                    remote=await server.Job(job,"prepare",ct,job.ArchiveHash,job.Size.ToString());
                    File.Delete(job.Archive);
                    if(!only)
                    {
                        await server.Check(ct);
                        if(server.Probe!.Issue(config.Family) is {} problem) {ShowError(problem);return;}
                        remote=await server.Job(job,"start",ct,server.Probe.Device);
                    }
                    TrainDetails.Text=StatusLine.Text=StateLabel(remote.State);
                }
                finally
                {
                    if(cloudJob==null) Directory.Delete(job.Snapshot,true);
                    else if(File.Exists(job.Archive)) File.Delete(job.Archive);
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested)
            {
                remote=null;
                TrainDetails.Text=cloudJob==null?T("操作已取消。","Canceled."):T("已取消本机操作，请找回任务确认远程状态。","Local operation canceled. Recover the job to confirm its state.");
                throw;
            }
            catch(Exception e)
            {
                remote=null;
                TrainDetails.Text=cloudJob!=null?T("未确认提交结果，请先找回原任务。","Submission unconfirmed. Recover the original job first."):
                    T("准备失败，请检查远程训练环境、权重和磁盘空间。","Preparation failed. Check environment, weights and disk space.");
                ShowError(TrainDetails.Text+"\n"+e.GetType().Name);
            }
        });
        if(!windowClosed && !closeAfterOperation && remote?.State is "starting" or "running") await Watch(false);
    }

    private bool ConfirmUpload(CloudJob job,DatasetExport data,string[] files,long length,bool only)
    {
        var action=only?T("仅上传","Upload only"):T("上传并训练","Upload and train");
        var dialog=new DialogWindow{Title=action,Owner=this,Width=540,Height=Math.Min(540,SystemParameters.WorkArea.Height)};
        var layout=new DockPanel{Margin=new Thickness(20)};
        dialog.Content=layout;
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(actions,Dock.Bottom);
        layout.Children.Add(actions);
        var accept=new Button{Content=action,Margin=new Thickness(8,0,0,0)};
        accept.SetResourceReference(StyleProperty,"PrimaryButton");
        accept.Click+=(_,_)=>dialog.DialogResult=true;
        actions.Children.Add(new Button{Content=T("取消","Cancel"),IsCancel=true});
        actions.Children.Add(accept);
        var cfg=job.Config;
        var labels=File.ReadLines(data.YamlPath).First(l=>l.StartsWith("names:"))[6..];
        var names=System.Text.Json.JsonSerializer.Deserialize<string[]>(labels)!;
        var details=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10),
            Text=$"{job.Profile.Server.Address}\n{job.Remote}\n{job.Project} · {job.Model} · {cfg.Epochs} epochs · {cfg.ImageSize}px · batch {cfg.Batch}\n"+
            T($"训练 {data.TrainCount} · 验证 {data.ValidationCount} · 跳过 {data.PendingCount} · {names.Length} 类",
              $"Train {data.TrainCount} · Validation {data.ValidationCount} · Skipped {data.PendingCount} · {names.Length} classes")+
            $"\nSHA-256 · {job.WeightHash}\n{length/1048576d:F2} MiB · {files.Length} "+T("个文件，包含图片和标注。","files including images and labels.")+
            "\n"+Billing};
        DockPanel.SetDock(details,Dock.Top);
        layout.Children.Add(details);
        layout.Children.Add(new ListBox{ItemsSource=names.Concat(files)});
        return dialog.ShowDialog()==true;
    }

    private async void CloudSync_Click(object sender,RoutedEventArgs e)
    {
        if(link?.Connected!=true && !ConnectServer()) return;
        await Watch(remote?.State=="ready");
    }

    private async Task Watch(bool start)
    {
        if(WatchingCloud || link is not {} server || cloudJob is not {} job) return;
        using var source=new CancellationTokenSource();
        watching=source;
        var ct=source.Token;
        cloudStopRequested=false;
        RefreshCloud();
        TrainProgress.Maximum=job.Config.Epochs;
        int plotted=0;
        try
        {
            if(start)
            {
                TrainDetails.Text=T("正在重新检测 GPU…","Rechecking GPU…");
                await server.Check(ct);
                if(server.Probe!.Issue(job.Config.Family) is { } issue){ShowError(issue);return;}
                if(!MessageDialog.Confirm(this,T("启动已上传的训练","Start uploaded job"),
                    $"{job.Project} · {job.Model}\n{job.Profile.Server.Address} · {server.Probe.Name}\n"+Billing,T("开始训练","Start training"))) return;
                remote=await server.Job(job,"start",ct,server.Probe.Device);
            }
            while(!ct.IsCancellationRequested)
            {
                var status=await server.Job(job,cloudStopRequested?"stop":"status",ct);
                ct.ThrowIfCancellationRequested();
                remote=status;
                TrainProgress.Value=Math.Min(status.Epoch,job.Config.Epochs);
                TrainDetails.Text=$"{status.Epoch}/{job.Config.Epochs} · {TimeSpan.FromSeconds(status.Elapsed):hh\\:mm\\:ss} · "+
                    T("上次同步 ","Last sync ")+DateTime.Now.ToString("HH:mm:ss");
                HardwareStatus.Text=status.Gpu??"";
                TrainLog.Text=status.Log??status.Error??"";
                TrainLog.ScrollToEnd();
                RefreshCloud();
                if(status.Epoch>plotted && status.State=="running")
                {
                    var csv=Path.Combine(job.Snapshot,"results.csv");
                    Directory.CreateDirectory(job.Snapshot);
                    UpdateInstaller.EnsurePlainPath(csv);
                    await server.Download(job,"trained/results.csv",csv,128L<<20,ct);
                    if(TrainingMetrics.ReadLive(job.Snapshot) is {} metrics)
                    {
                        LiveCharts.Children.Clear();
                        foreach(var card in TrainingReportDialog.LiveCharts(metrics,YoloTask.Detect))LiveCharts.Children.Add(card);
                        MonitorToggle.Visibility=Visibility.Visible;
                        if(plotted==0)ShowCurves(true);
                        plotted=status.Epoch;
                    }
                }
                if(status.State=="completed")
                {
                    importing=true;
                    RefreshControls();
                    string? alternate=null;
                    if(!job.OwnsProject())
                    {
                        var picker=new OpenFolderDialog{Title=T("原项目不存在，请选择同盘另存目录","Original project missing. Choose another folder on the same drive.")};
                        if(picker.ShowDialog(this)!=true)return;
                        alternate=picker.FolderName;
                    }
                    TrainDetails.Text=T("正在取回并校验训练结果…","Downloading and verifying results…");
                    await Task.Run(()=>job.Import(server,status,ct,alternate),ct);
                    ct.ThrowIfCancellationRequested();
                    RefreshHistory(modelPath,false);
                    var imported=trainingRuns.FirstOrDefault(r=>r.OutputDirectory==job.Destination);
                    if(imported!=null && TrainingMetrics.Load(imported) is {} finalMetrics)
                    {
                        LiveCharts.Children.Clear();
                        foreach(var card in TrainingReportDialog.LiveCharts(finalMetrics,YoloTask.Detect)) LiveCharts.Children.Add(card);
                        MonitorToggle.Visibility=Visibility.Visible;
                        ShowCurves(true);
                    }
                    TrainDetails.Text=T("结果已保存。","Results saved. ")+Billing;
                    if(!IsActive)(Application.Current as App)?.TrainingFinished(job.Project);
                    ShowSuccess(T("云端结果已保存","Cloud results saved"));
                    return;
                }
                if(status.State is not ("running" or "starting" or "stopping"))
                {
                    ShowCurves(false);
                    TrainDetails.Text=StateLabel(status.State);
                    return;
                }
                await Task.Delay(2500,ct);
            }
        }
        catch(Exception) when(ct.IsCancellationRequested){}
        catch(Exception)
        {
            if(!importing) DisconnectCloud();
            TrainDetails.Text=importing?T("回传失败，保留远程结果，可重新取回。","Download failed. Remote results retained. Retry download."):
                T("状态未知，请重新连接并找回任务。","Unknown status. Reconnect to recover the job.");
            ShowError(TrainDetails.Text+"\n"+Billing);
        }
        finally
        {
            watching=null;
            importing=false;
            if(!windowClosed)RefreshControls();
        }
    }

    private void CloudStop_Click(object sender,RoutedEventArgs e)
    {
        if(MessageDialog.Confirm(this,T("停止这次云端训练？","Stop this cloud run?"),cloudJob?.Project+"\n"+Billing,T("停止训练","Stop training")))
        {cloudStopRequested=true;RefreshCloud();}
    }

    private void CloudDetach_Click(object sender,RoutedEventArgs e)
    {
        if(cloudJob!=null && !MessageDialog.Confirm(this,T("断开查看","Disconnect"),T("仅断开连接，远程任务会继续运行。","Disconnecting leaves the remote job running. ")+Billing,T("断开","Disconnect")))return;
        DisconnectCloud();
        RefreshCloud();
    }

    private bool ConfirmCloudExit()=>cloudJob==null || MessageDialog.Confirm(this,T("退出 YoloHelper","Exit YoloHelper"),
        T("退出不会停止云端训练。未完成的传输可能中断。","Exiting leaves cloud training running and may interrupt transfers. ")+Billing,T("退出","Exit"));

    private void DisconnectCloud()
    {
        watching?.Cancel();
        link?.Dispose();
        link=null;
        remote=null;
        HardwareStatus.Text="";
    }

    private async void CloudClean_Click(object sender,RoutedEventArgs e)
    {
        if(cloudJob is not {} job || link is not {} server || WatchingCloud)return;
        if(remote?.State=="completed" && !job.Imported && !MessageDialog.Confirm(this,T("本机尚无此模型","Model not in project"),
            T("请先取回或另存结果。继续清理可能丢失唯一的模型。","Download or save results first. Cleanup may delete the only copy."),T("仍要继续","Continue anyway")))return;
        if(!MessageDialog.Confirm(this,T("永久删除远程任务数据？","Permanently delete remote job files?"),
            job.Profile.Server.Address+"\n"+job.Remote+"\n"+T("包含数据集和全部远程模型。此操作无法撤销。","Includes the dataset and all remote weights. This cannot be undone."),T("永久删除","Delete permanently")))return;
        await DoAsync(Activity.Cloud,async ct=>{
            await server.Job(job,"clean",ct);
            DismissJob();
        });
    }

    private void CloudArchive_Click(object sender,RoutedEventArgs e)
    {
        if(cloudJob==null || WatchingCloud)return;
        if(MessageDialog.Confirm(this,T("移出当前任务","Dismiss job"),cloudJob.Remote+"\n"+
            T("将失去应用内找回入口，并清理本机临时快照。服务器文件和运行中的训练会保留。","Removes in-app recovery and the temporary local snapshot. Remote files and running jobs remain. ")+Billing,T("移出","Dismiss")))
        {
            try {DismissJob();}catch{ShowError(T("清理本机记录失败。","Could not clear local record."));}
        }
    }

    private void DismissJob()
    {
        if(cloudJob is not {} job)return;
        CloudJob.Save<CloudJob?>("active",null);
        cloudJob=null;
        remote=null;
        ResetTrainingView();
        RefreshControls();
        if(Guid.TryParseExact(job.Id,"N",out _) && Directory.Exists(job.Snapshot))
        {
            UpdateInstaller.EnsurePlainPath(job.Snapshot);
            Directory.Delete(job.Snapshot,true);
        }
    }
}
