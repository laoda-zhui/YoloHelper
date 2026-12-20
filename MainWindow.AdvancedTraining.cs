using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private TrainingConfig config = new();
    private TrainingConfig? savedConfig;
    private string? initialWeight;
    private int completionAction;
    private bool restoring;
    private List<(string Job, TrainingConfig Config)> interrupted = [];

    private void RestoreTraining()
    {
        CloseModelChoices();
        restoring = true;
        savedConfig = project == null ? null : TrainingConfig.Read(project.DirectoryPath);
        config = savedConfig ?? new();
        initialWeight = null;
        completionAction = 0;
        ModelFamily.ItemsSource = project?.Task == YoloTask.Detect ? ModelWeights.Families : new[] { "YOLOv8" };
        ModelFamily.SelectedItem = project?.Task == YoloTask.Detect ? config.Family : "YOLOv8";
        ModelSize.SelectedItem = config.Size;
        Epochs.Text = config.Epochs.ToString();
        ImageSize.Text = config.ImageSize.ToString();
        Batch.Text = config.Batch.ToString();
        restoring = false;
        RefreshAdvanced();
        FindInterrupted();
    }

    private void SaveTraining(object? sender = null, RoutedEventArgs? e = null)
    {
        if (restoring || project is null) return;
        config = config with {
            Family = ModelFamily.SelectedItem as string ?? "YOLOv8",
            Size = ModelSize.SelectedItem as string ?? "n",
            Epochs = int.TryParse(Epochs.Text,out int n) && n>0 ? n : config.Epochs,
            ImageSize = int.TryParse(ImageSize.Text,out int s) && s>0 && s%32==0 ? s : config.ImageSize,
            Batch = int.TryParse(Batch.Text,out int b) && b>0 ? b : config.Batch
        };
        // Focus can move repeatedly between fields without any edit. Avoid
        // blocking keyboard navigation on a file replacement for each move.
        if (config == savedConfig || !Directory.Exists(project.DirectoryPath)) return;
        try
        {
            TrainingConfig.Save(project.DirectoryPath, config);
            savedConfig = config;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { StatusLine.Text = T("无法保存项目训练参数。","Could not save project training settings."); }
    }

    private void RefreshAdvanced()
    {
        RefreshWeightChoice();
        ModelHint.Visibility = initialWeight == null ? Visibility.Visible : Visibility.Collapsed;
        var summary = new List<string>();
        if (initialWeight != null) summary.Add(T("初始权重 ","Initial weights ") + Path.GetFileName(initialWeight));
        if (config.Optimizer != "auto") summary.Add($"{config.Optimizer} · LR {config.LearningRate}");
        if (config.Patience != 100) summary.Add(T($"提前停止 {config.Patience}",$"Patience {config.Patience}"));
        if (!IsCloud && completionAction != 0) summary.Add(completionAction == 1 ? T("提示休眠","Ask to hibernate") : T("提示关机","Ask to shut down"));
        AdvancedSummary.Text = string.Join("   ·   ",summary);
        AdvancedSummary.Visibility = summary.Count==0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshTrainingRecommendation();
    }

    private void AdvancedTraining_Click(object sender, RoutedEventArgs e)
    {
        if (project is not { } selected) return;
        var dialog = new AdvancedTrainingDialog(config,initialWeight,completionAction,
            trainingRuns.Where(r => r.ProjectDirectory == selected.DirectoryPath && r.Task == selected.Task),(Style)TrainPage.FindResource("TrainingHelp"),IsCloud) { Owner=this };
        if (dialog.ShowDialog()!=true) return;
        config=dialog.Result;
        initialWeight=dialog.Initial;
        if (!IsCloud) completionAction=dialog.Power;
        SaveTraining();
        RefreshAdvanced();
    }

    private void FindInterrupted()
    {
        interrupted.Clear();
        if (project != null)
        {
            var runs=Path.Combine(project.DirectoryPath,"runs");
            try
            {
                if (Directory.Exists(runs))
                    foreach (var job in Directory.EnumerateDirectories(runs).OrderDescending())
                    {
                        if (File.Exists(Path.Combine(job,"history.json")) || Path.GetFileName(job).StartsWith('.') ||
                            !File.Exists(Path.Combine(job,"dataset","data.yaml"))) continue;
                        var weights=Path.Combine(job,"trained","weights");
                        if ((File.Exists(Path.Combine(weights,"last.pt")) || File.Exists(Path.Combine(weights,"resume.pt"))) &&
                            TrainingConfig.Read(job) is { } saved) interrupted.Add((job,saved));
                    }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogTrain(e.Message); }
        }
        ResumeTrainingButton.Visibility = interrupted.Count>0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ResumeTraining_Click(object sender, RoutedEventArgs e)
    {
        FindInterrupted();
        if (interrupted.Count==0) return;
        var picker=new ResumeDialog(interrupted) { Owner=this };
        if (picker.ShowDialog()!=true) return;
        var item=interrupted[picker.Index];
        await RunTrainingAsync(item.Config,item.Job);
    }

    private async Task ConfirmPowerAsync(int action)
    {
        if (action==0 || IsBusy || closeAfterOperation || !IsVisible) return;
        var label=action==1 ? T("休眠","Hibernate") : T("关机","Shut down");
        if (!MessageDialog.Confirm(this,label,T($"训练已完成。请保存其他程序中的工作。现在{label}吗？",
            $"Training finished. Save work in other applications. {label} now?"),label)) return;
        try
        {
            using var process=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe"),
                action==1 ? "/h" : "/s /t 0") { UseShellExecute=false,CreateNoWindow=true });
            if (process!=null) await process.WaitForExitAsync();
            if (process?.ExitCode!=0) ShowError(T("系统无法执行电源操作，请检查权限和休眠设置。","Check power settings and permissions."));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowError(e.Message); }
    }

    private sealed class ResumeDialog : DialogWindow
    {
        internal int Index;
        public ResumeDialog(List<(string Job, TrainingConfig Config)> jobs)
        {
            Title=T("断点续训","Resume training");
            Width=500;
            SizeToContent=SizeToContent.Height;
            var body=new StackPanel { Margin=new Thickness(20) };
            Content=body;
            body.Children.Add(new TextBlock { Text=T("沿用原训练的数据集快照和参数，从完整断点继续。新标注不会加入。","Resume the original dataset and settings. New annotations are excluded."), TextWrapping=TextWrapping.Wrap });
            var list=new ComboBox { Margin=new Thickness(0,14,0,16) };
            foreach(var (job,c) in jobs)
            {
                var label=c.Imported ? T("导入权重","Imported") : $"{c.Family}{c.Size}";
                var updated=File.GetLastWriteTime(Path.Combine(job,"trained","results.csv"));
                list.Items.Add($"{updated:g} · {label} · {c.Epochs} {T("轮","epochs")} · {Path.GetFileName(job)[^Math.Min(6,Path.GetFileName(job).Length)..]}");
            }
            list.SelectedIndex=0;
            body.Children.Add(list);
            var row=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
            body.Children.Add(row);
            row.Children.Add(new Button { Content=T("取消","Cancel"),IsCancel=true });
            var ok=new Button { Content=T("继续训练","Resume"),Margin=new Thickness(8,0,0,0) };
            ok.SetResourceReference(StyleProperty,"PrimaryButton");
            row.Children.Add(ok);
            ok.Click+=(_,_)=>{Index=list.SelectedIndex;DialogResult=true;};
        }
    }
}
