using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class CloudServerDialog : DialogWindow
{
    private readonly TextBox address = new();
    private readonly TextBox root = new();
    private readonly ComboBox python = new() { IsEditable=true };
    private readonly PasswordBox password = new() { Padding=new Thickness(8,6,8,6),MinHeight=33 };
    private readonly TextBlock info = new() { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,12,0,8) };
    private readonly StackPanel login=new(), environment=new() { Visibility=Visibility.Collapsed };
    private readonly Button next=new(), repair=new(), use=new();
    private readonly CancellationTokenSource lifetime=new();
    private readonly CloudProfile? previous;
    private readonly CloudJob? active;
    private string? privateKey;
    private bool reset;
    internal CloudConnection? Link {get;private set;}

    internal CloudServerDialog(CloudJob? job)
    {
        active=job;
        previous=job?.Profile ?? CloudJob.Load<CloudProfile>("server");
        Title=T("连接云服务器","Connect to server");
        Width=550;
        SizeToContent=SizeToContent.Height;
        var panel=new StackPanel { Margin=new Thickness(23) };
        Content=new ScrollViewer { Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=SystemParameters.WorkArea.Height-70 };
        panel.Children.Add(login);
        panel.Children.Add(environment);
        static void Label(StackPanel p,string text) => p.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,6)});
        Label(login,T("从 AutoDL 复制 SSH 登录指令，或输入 用户名@服务器。","Paste an AutoDL SSH command or enter user@host."));
        address.ToolTip="ssh -p 12345 root@server.example";
        if (previous?.Server is { } s)
            address.Text=$"ssh -p {s.Port} {s.User}@"+(s.Host.Contains(':')?"["+s.Host+"]":s.Host);
        address.IsReadOnly=job!=null;
        login.Children.Add(address);
        Label(login,T("示例   ssh -p 12345 root@server.example","Example   ssh -p 12345 root@server.example"));
        var key=new Button{Content=T("使用私钥文件…","Use private key…"),HorizontalAlignment=HorizontalAlignment.Left};
        key.Click+=(_,_)=>{
            if (privateKey==null)
            {
                var file=new OpenFileDialog{Title=T("选择私钥","Select private key")};
                if (file.ShowDialog(this)!=true) return;
                privateKey=file.FileName;
            }
            else privateKey=null;
            password.Clear();
            key.Content=privateKey==null?T("使用私钥文件…","Use private key…"):T("改用密码","Switch to password")+" · "+Path.GetFileName(privateKey);
        };
        login.Children.Add(key);
        Label(login,T("密码或私钥口令（仅本次连接使用）","Password or key passphrase (session only)"));
        password.SetResourceReference(BackgroundProperty,"Field");
        password.SetResourceReference(ForegroundProperty,"Ink");
        password.SetResourceReference(BorderBrushProperty,"Rule");
        login.Children.Add(password);
        if (previous!=null && job==null)
        {
            var forget=new Button { Content=T("重置主机信任…","Reset host trust…"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0) };
            forget.Click+=(_,_)=>reset=MessageDialog.Confirm(this,Title,previous.Server.Address+"\n"+previous.Fingerprint+"\n\n"+
                T("仅在平台已确认重装或更换主机后重置。下一步需重新核对指纹。","Only reset after checking the replacement with your provider. Verify the new key next."),T("重新核对","Verify again"));
            login.Children.Add(forget);
        }
        Label(environment,T("远程 Python · 可输入绝对路径","Remote Python · select or enter an absolute path"));
        environment.Children.Add(python);
        Label(environment,T("服务器工作目录","Server workspace"));
        root.IsReadOnly=job!=null;
        environment.Children.Add(root);
        python.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>use.IsEnabled=false));
        root.TextChanged+=(_,_)=>use.IsEnabled=false;
        info.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
        info.Text=T("记住服务器、指纹和路径。不会保存密码或私钥。","Remembers server, fingerprint and paths. Passwords and keys are never saved.");
        panel.Children.Add(info);
        var row=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        panel.Children.Add(row);
        var cancel=new Button{Content=T("取消","Cancel"),IsCancel=true};
        next.Content=T("连接并检查","Connect and check");
        next.SetResourceReference(StyleProperty,"PrimaryButton");
        use.Content=T("使用此服务器","Use server");
        repair.Content=T("准备依赖…","Set up packages…");
        use.Visibility=repair.Visibility=Visibility.Collapsed;
        foreach(var b in new[]{cancel,repair,next,use}) { b.Margin=new Thickness(6,6,0,0);row.Children.Add(b); }
        next.Click+=async (_,_)=>await Run(false);
        repair.Click+=async (_,_)=>await Run(true);
        use.Click+=(_,_)=>{
            try { CloudJob.Save("server",Link!.Profile); DialogResult=true; }
            catch { info.Text=T("无法保存本机服务器配置。","Could not save the server profile locally."); }
        };
        Closed+=(_,_)=>{lifetime.Cancel();password.Clear();if(DialogResult!=true)Link?.Dispose();};
    }

    private async Task Run(bool install)
    {
        var ct=lifetime.Token;
        next.IsEnabled=use.IsEnabled=repair.IsEnabled=login.IsEnabled=environment.IsEnabled=false;
        try
        {
            if (Link==null)
            {
                var host=CloudHost.Parse(address.Text);
                var profile=previous?.Server==host ? previous : new CloudProfile(host,"","","");
                info.Text=T("正在核对服务器身份…","Verifying server identity…");
                var link=await CloudConnection.Connect(reset?profile with {Fingerprint=""}:profile,password.Password,privateKey,
                    fp=>!ct.IsCancellationRequested && MessageDialog.Confirm(this,T("核对主机指纹","Verify server key"),
                        host.Address+"\n\n"+fp+"\n\n"+T("请通过平台控制台或管理员核对后再连接。","Verify this key with the provider or administrator before connecting."),
                        T("已核对并连接","Trust and connect")),ct);
                if(ct.IsCancellationRequested){link.Dispose();return;}
                Link=link;
                password.Clear();
                login.Visibility=Visibility.Collapsed;
                environment.Visibility=use.Visibility=Visibility.Visible;
                next.Content=T("重新检查","Recheck");
                python.ItemsSource=Link.Interpreters;
                python.Text=Link.Profile.Python;
                root.Text=Link.Profile.Root;
            }
            info.Text=T("正在检查路径、空间和运算能力…","Checking paths, free space and model compatibility…");
            await Link.Inspect(python.Text.Trim(),root.Text.Trim(),ct);
            if (install)
            {
                if(!MessageDialog.Confirm(this,Title,Link.Profile.Root+"/env-…\n\n"+
                    T("将创建独立虚拟环境，沿用当前 PyTorch 和 torchvision，通过 pip 下载 Ultralytics 及依赖。可能产生网络、存储和实例费用。取消后可能留下未完成的环境。",
                      "Create a venv using existing PyTorch and torchvision. Download Ultralytics and dependencies via pip. Network, storage and instance charges may apply. Canceling may leave an unfinished environment."),
                    T("创建并安装","Create and install"))) return;
                info.Text=T("正在创建独立环境…","Preparing an isolated environment…");
                python.Text=await Link.Install(ct);
                await Link.Inspect(python.Text,root.Text.Trim(),ct);
            }
            var space=$"{Link.Free/1073741824d:F1} GiB "+T("可用","free");
            // Downloading and stopping a job only need the standard library.
            try
            {
                if(active==null || next.Tag!=null || install) await Link.Check(ct);
                next.Tag=true;
                var p=Link.Probe;
                info.Text=space+"\n"+(p==null?T("可找回任务，启动前会重新检测。","Ready to recover. Checks run again before training."):
                    $"Python {p.Python} · PyTorch {p.Torch} · Ultralytics {p.Ultralytics}\n{p.Name}\n"+
                    string.Join("   ",ModelWeights.Families.Select(f=>f+(p.Issue(f)==null?" ✓":" !")))+
                    (p.Device=="cpu"?"\n"+p.Issue("YOLOv8"):""));
                repair.Visibility=Visibility.Collapsed;
            }
            catch(Exception) when (!ct.IsCancellationRequested)
            {
                info.Text=space+"\n"+T("训练检测未通过。请选择 Python 3.10+、PyTorch 2.6+、匹配的 torchvision 和 Ultralytics 8.4.230+。仍可仅上传或找回任务。",
                    "Check failed. Choose Python 3.10+, PyTorch 2.6+, matching torchvision and Ultralytics 8.4.230+. Upload only and recovery remain available.");
                repair.Visibility=Visibility.Visible;
            }
            use.IsEnabled=true;
        }
        catch(OperationCanceledException){ info.Text=T("已取消。","Canceled."); }
        catch(Exception e){info.Text=e is IOException or InvalidDataException ? e.Message : T("连接异常，请重新连接。","Connection interrupted. Reconnect.");}
        finally {next.IsEnabled=repair.IsEnabled=login.IsEnabled=environment.IsEnabled=true;}
    }
}
