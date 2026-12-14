using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private readonly Stopwatch trainingClock = new();
    private readonly Queue<double> epochTimes = new();
    private readonly DispatcherTimer monitorTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private TimeSpan epochEnd;
    private int epochsRemaining;
    private CancellationTokenSource? sampling;
    private int sampleTick;
    private readonly SystemLoad load = new();

    private void MonitorToggle_Click(object sender, RoutedEventArgs e) => ShowCurves(LiveScroll.Visibility != Visibility.Visible);

    private void ShowCurves(bool curves)
    {
        MonitorTitle.Text = curves ? T("实时曲线", "Live metrics") : T("训练日志", "Training log");
        MonitorToggle.Content = "⇄  " + (curves ? T("训练日志", "Training log") : T("实时曲线", "Live metrics"));
        TrainLog.Visibility = curves ? Visibility.Collapsed : Visibility.Visible;
        LiveScroll.Visibility = curves ? Visibility.Visible : Visibility.Collapsed;
        TrainEmpty.Opacity = curves ? 0 : 1;
    }

    private void ResetTrainingView()
    {
        MonitorToggle.Visibility = Visibility.Collapsed;
        LiveCharts.Children.Clear();
        ShowCurves(false);
        TrainTime.Text = TrainDetails.Text = "";
        TrainLog.Clear();
        TrainProgress.Value = 0;
    }

    private void StartTrainingMonitor(int epochs)
    {
        TrainSetupHeading.Text = T($"正在训练 · {project?.Name} · YOLOv8{ModelSize.SelectedItem}", $"Training · {project?.Name} · YOLOv8{ModelSize.SelectedItem}");
        TrainSetup.Visibility = Visibility.Collapsed;
        MonitorToggle.Visibility = Visibility.Visible;
        LiveCharts.Children.Clear();
        LiveCharts.Children.Add(new TextBlock
        {
            Text = T("首轮验证结束后显示曲线。可切换到训练日志查看准备进度。",
                "Charts appear after the first validation. Check the log for setup progress."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12)
        });
        LiveScroll.ScrollToHome();
        ShowCurves(true);
        epochTimes.Clear();
        epochsRemaining = epochs;
        trainingClock.Restart();
        sampling = new();
        sampleTick = 0;
        monitorTimer.Tick += MonitorTick;
        monitorTimer.Start();
        MonitorTick(this, EventArgs.Empty);
    }

    private void UpdateTrainingMonitor(int done, double seconds, TrainingMetrics? metrics, YoloTask task)
    {
        epochsRemaining = Math.Max(0, (int)TrainProgress.Maximum - done);
        epochEnd = trainingClock.Elapsed;
        if (seconds is > 0 and < 864000)
        {
            epochTimes.Enqueue(seconds);
            if (epochTimes.Count > 5) epochTimes.Dequeue();
        }
        UpdateClock();
        if (metrics is null) return;
        LiveCharts.Children.Clear();
        foreach (var card in TrainingReportDialog.LiveCharts(metrics, task))
        {
            card.Margin = new Thickness(3,0,3,6);
            LiveCharts.Children.Add(card);
        }
    }

    private void UpdateClock()
    {
        static string Format(TimeSpan t) => $"{(long)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        var elapsed = Format(trainingClock.Elapsed);
        TrainTime.Text = T($"已用 {elapsed}", $"Elapsed {elapsed}");
        if (epochTimes.Count == 0 || !trainingClock.IsRunning) return;
        var last = Format(TimeSpan.FromSeconds(epochTimes.Last()));
        TrainTime.Text += T($"   上轮 {last}", $"   Last epoch {last}");
        if (epochsRemaining == 0) { TrainTime.Text += T("   正在完成验证", "   Finalizing"); return; }
        double eta = epochTimes.Average() * epochsRemaining - (trainingClock.Elapsed - epochEnd).TotalSeconds;
        string remaining = eta is >= 1 and < 8e11 ? Format(TimeSpan.FromSeconds(eta)) : "…";
        TrainTime.Text += T($"   预计剩余 {remaining}", $"   ETA {remaining}");
    }

    private async void MonitorTick(object? sender, EventArgs e)
    {
        UpdateClock();
        if (sampling is not { } current || sampleTick++ % 3 != 0) return;
        var ct = current.Token;
        var status = await Task.Run(() => load.ReadAsync(ct));
        if (!ct.IsCancellationRequested) HardwareStatus.Text = status;
    }

    private void StopTrainingMonitor()
    {
        monitorTimer.Stop();
        monitorTimer.Tick -= MonitorTick;
        sampling?.Cancel();
        sampling?.Dispose();
        sampling = null;
        trainingClock.Stop();
        UpdateClock();
        HardwareStatus.Text = "";
        TrainSetupHeading.Text = T("训练配置", "Training setup");
        TrainSetup.Visibility = Visibility.Visible;
        if (TrainProgress.Value == 0)
        {
            ShowCurves(false);
            MonitorToggle.Visibility = Visibility.Collapsed;
        }
    }
}

internal sealed class SystemLoad
{
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        public uint Length, Load;
        public ulong Physical, Available, Page, FreePage, Virtual, FreeVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref Memory memory);

    private long idle, total;
    internal async Task<string> ReadAsync(CancellationToken ct)
    {
        string cpu = "…";
        if (GetSystemTimes(out var free, out var kernel, out var user))
        {
            long ticks = kernel + user;
            if (total > 0 && ticks > total)
                cpu = Math.Clamp(1 - (free - idle) / (double)(ticks - total), 0, 1).ToString("0%");
            (idle, total) = (free, ticks);
        }
        var memory = new Memory { Length = (uint)Marshal.SizeOf<Memory>() };
        string ram = GlobalMemoryStatusEx(ref memory) ? $"{memory.Load}%" : "—";
        string text = T($"CPU {cpu}   内存 {ram}", $"CPU {cpu}   RAM {ram}");
        string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(smi)) smi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
        if (!File.Exists(smi) || ct.IsCancellationRequested) return text;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(2000);
        using var process = new Process { StartInfo = new ProcessStartInfo(smi,
            "--query-gpu=index,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true } };
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            foreach (var line in (await output).Split('\n'))
            {
                var f = line.Split(',', StringSplitOptions.TrimEntries);
                if (f.Length != 5 || !int.TryParse(f[0], out _)) continue;
                string Number(int i) => double.TryParse(f[i], System.Globalization.CultureInfo.InvariantCulture, out var n)
                    ? n.ToString("0") : "—";
                text += $"    GPU {f[0]}  {Number(1)}%   {Number(2)}/{Number(3)} MiB   {Number(4)}°C";
            }
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { }
        return text;
    }
}
