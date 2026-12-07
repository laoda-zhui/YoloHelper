using System.Windows;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private string? lastAutoPrompt;
    private string? lastAutoModel;
    private string? lastAutoMode;

    private async void AutoAnnotation_Click(object sender, RoutedEventArgs e)
    {
        if (environment is null)
        {
            Navigate("deploy");
            StatusLine.Text = "自动标注需要先完成环境部署。";
            return;
        }
        if (project is not { } current || annotation.CurrentImage is null) return;

        var history = YoloRunner.GetHistory(settings.Root).Where(run => run.Task == current.Task).ToArray();
        var dialog = new AutoAnnotationDialog(current, history, lastAutoPrompt, lastAutoModel, lastAutoMode) { Owner = this };
        if (dialog.ShowDialog() != true || !annotation.PrepareAutoAnnotation()) return;
        lastAutoMode = dialog.ModeName;
        if (dialog.RegionLabel is { } label)
        {
            annotation.BeginAutoRegion(label);
            StatusLine.Text = "请在画布上拖出一个框，圈住要分割的目标。";
            return;
        }
        if (dialog.Prompt is not null) lastAutoPrompt = dialog.Prompt;
        if (dialog.Model is not null) lastAutoModel = dialog.Model;
        await RunAutoAnnotationAsync(dialog.Model, dialog.Prompt, dialog.Confidence);
    }

    private async Task RunAutoAnnotationAsync(string? model, string? prompt, double confidence, AutoAnnotationRegion? region = null)
    {
        if (environment is not { } installed || project is not { } current || annotation.CurrentImage is not { } image) return;
        var device = CurrentDevice;
        await DoAsync(Activity.AutoAnnotation, async ct =>
        {
            var result = await YoloRunner.AnnotateAsync(installed, device, current.Task, current.GetImagePath(image), model, prompt,
                confidence, message => _ = Dispatcher.InvokeAsync(() =>
                {
                    if (activity == Activity.AutoAnnotation && !string.IsNullOrWhiteSpace(message)) StatusLine.Text = message;
                }), ct, region);
            ct.ThrowIfCancellationRequested();
            var review = annotation.PreviewAutoAnnotations(result);
            StatusLine.Text = review.Proposed > 0
                ? $"已生成 {review.Proposed} 个候选{(review.Skipped > 0 ? $"，略过 {review.Skipped} 个" : "")}。确认后点击「应用所选」。"
                : review.Skipped > 0 ? $"没有可应用的新候选，略过了 {review.Skipped} 个结果。" : "没有识别到目标。";
        });
    }
}
