using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace YoloStudio;

internal sealed partial class AutoAnnotationDialog
{
    private const int MaxLogCharacters = 24000;
    private readonly Func<Action<string>, Action<int?>, CancellationToken, Task> prepareGestureModel;
    private readonly Button loadModel = new() { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock preparationStatus = new() { Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar modelProgress = new()
    {
        Height = 6, Maximum = 100, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed
    };
    private readonly TextBox preparationLog = new()
    {
        Height = 116, Margin = new Thickness(0, 10, 0, 0), IsReadOnly = true, AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalContentAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed
    };
    private CancellationTokenSource? preparation;
    private bool gestureModelReady;
    private bool closeAfterPreparation;

    private void AddModelPreparationControls()
    {
        var contents = new StackPanel();
        var card = new Border { Child = contents, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
        card.SetResourceReference(StyleProperty, "Card");
        var header = new DockPanel();
        DockPanel.SetDock(loadModel, Dock.Right);
        header.Children.Add(loadModel);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(new TextBlock { Text = "EfficientSAM", FontWeight = FontWeights.SemiBold });
        preparationStatus.SetResourceReference(StyleProperty, "Hint");
        AutomationProperties.SetLiveSetting(preparationStatus, AutomationLiveSetting.Polite);
        details.Children.Add(preparationStatus);
        header.Children.Add(details);
        contents.Children.Add(header);

        modelProgress.SetResourceReference(ForegroundProperty, "Accent");
        AutomationProperties.SetName(modelProgress, T("模型下载进度", "Model download progress"));
        contents.Children.Add(modelProgress);
        AutomationProperties.SetName(preparationLog, T("模型准备日志", "Model preparation log"));
        contents.Children.Add(preparationLog);
        gestureFields.Children.Add(card);

        SetIdleStatus(gestureModelReady
            ? T("模型已驻留，可连续划线或框选。", "Model ready for repeated strokes and boxes.")
            : T("首次需准备组件并下载约 40 MiB 的模型。", "First use installs the components and downloads a model of about 40 MiB."));
        loadModel.Click += async (_, _) =>
        {
            if (preparation is not null) CancelPreparation();
            else await PrepareModelAsync();
        };
        Closing += CancelBeforeClosing;
    }

    private async Task PrepareModelAsync()
    {
        using var cancellation = new CancellationTokenSource();
        preparation = cancellation;
        gestureModelReady = false;
        modes.IsEnabled = start.IsEnabled = false;
        error.Text = "";
        loadModel.Content = T("停止加载", "Stop loading");
        preparationStatus.Text = T("正在检查组件并准备模型…", "Checking components and preparing the model…");
        modelProgress.Value = 0;
        modelProgress.IsIndeterminate = true;
        modelProgress.Visibility = Visibility.Visible;
        preparationLog.Clear();
        preparationLog.Visibility = Visibility.Visible;

        void Report(Action update)
        {
            void Apply()
            {
                if (ReferenceEquals(preparation, cancellation) && !cancellation.IsCancellationRequested) update();
            }
            if (Dispatcher.CheckAccess()) Apply();
            else _ = Dispatcher.InvokeAsync(Apply);
        }

        try
        {
            await prepareGestureModel(
                line => Report(() => AppendPreparationLog(line)),
                percent => Report(() => UpdateModelProgress(percent)), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            gestureModelReady = true;
            modelProgress.IsIndeterminate = false;
            modelProgress.Value = 100;
            SetIdleStatus(T("模型已驻留，可连续划线或框选。", "Model ready for repeated strokes and boxes."));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetIdleStatus(T("已停止加载。可以重新加载模型。", "Loading stopped. You can load the model again."));
        }
        catch (Exception failure)
        {
            AppendPreparationLog(failure.Message);
            SetIdleStatus(T("加载失败。请查看日志后重试。", "Loading failed. Check the log and try again."));
        }
        finally
        {
            preparation = null;
            modes.IsEnabled = loadModel.IsEnabled = true;
            if (!gestureModelReady) modelProgress.Visibility = Visibility.Collapsed;
            RefreshMode();
            if (closeAfterPreparation) _ = Dispatcher.InvokeAsync(Close);
        }
    }

    private void SetIdleStatus(string text)
    {
        preparationStatus.Text = text;
        loadModel.Content = gestureModelReady ? T("重新加载", "Reload") : T("加载模型", "Load model");
    }

    private void UpdateModelProgress(int? percent)
    {
        modelProgress.IsIndeterminate = percent is null;
        if (percent is { } value)
        {
            modelProgress.Value = Math.Clamp(value, 0, 100);
            preparationStatus.Text = T($"正在下载模型 · {modelProgress.Value:0}%", $"Downloading model · {modelProgress.Value:0}%");
        }
        else
        {
            preparationStatus.Text = T("正在准备组件或验证模型…", "Preparing components or verifying the model…");
        }
    }

    private void AppendPreparationLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (line.Length > MaxLogCharacters / 2) line = line[^(MaxLogCharacters / 2)..];
        if (preparationLog.Text.Length > MaxLogCharacters)
            preparationLog.Text = preparationLog.Text[^(MaxLogCharacters / 2)..];
        preparationLog.AppendText(line + Environment.NewLine);
        preparationLog.ScrollToEnd();
    }

    private void CancelPreparation()
    {
        if (preparation is not { IsCancellationRequested: false } pending) return;
        loadModel.IsEnabled = false;
        preparationStatus.Text = T("正在停止加载…", "Stopping model preparation…");
        pending.Cancel();
    }

    private void CancelBeforeClosing(object? sender, CancelEventArgs e)
    {
        if (preparation is null) return;
        e.Cancel = true;
        closeAfterPreparation = true;
        CancelPreparation();
    }
}
