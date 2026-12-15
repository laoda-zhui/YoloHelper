using System.Windows;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private string? lastAutoPrompt;
    private string? lastAutoModel;
    private string? lastAutoMode;
    private string? lastAutoClass;
    private string? lastAutoClassProject;
    private PreparedGestureModel? preparedGestureModel;
    private void ReleaseGesture()
    {
        preparedGestureModel?.Dispose();
        preparedGestureModel = null;
    }

    private async void AutoAnnotation_Click(object sender, RoutedEventArgs e)
    {
        if (environment is not { } installed)
        {
            Navigate("deploy");
            StatusLine.Text = T("自动标注需要先完成环境部署。", "Set up the environment before using auto-labeling.");
            return;
        }
        if (IsBusy || capturing || project is not { } current || annotation.CurrentImage is null) return;

        var history = trainingRuns.Where(run => run.Task == current.Task).ToArray();
        var previousClass = lastAutoClassProject == current.DirectoryPath ? lastAutoClass : annotation.CurrentClassName;
        var dialog = new AutoAnnotationDialog(current, history, lastAutoPrompt, lastAutoModel, lastAutoMode, previousClass,
            async (log, progress, ct) =>
            {
                ReleaseGesture();
                preparedGestureModel = await YoloRunner.PrepareGestureModelAsync(installed, log, progress, ct);
            }, preparedGestureModel is { Alive: true } && preparedGestureModel.Environment == installed,
            File.Exists(PreparedGestureModel.Marker(installed))) { Owner = this };
        capturing = true;
        bool accepted;
        try { accepted = dialog.ShowDialog() == true; }
        finally
        {
            capturing = false;
            ScheduleUpdatePrompt();
        }
        if (!accepted || !annotation.PrepareAutoAnnotation()) return;
        lastAutoMode = dialog.ModeName;
        if (dialog.GestureLabel is { } label)
        {
            lastAutoClass = label;
            lastAutoClassProject = current.DirectoryPath;
            if (dialog.UsesStroke)
            {
                annotation.BeginAutoStroke(label);
                StatusLine.Text = T("在目标表面按住左键划一小段，松开后生成候选。", "Drag a short stroke inside the object and release to suggest a label.");
            }
            else
            {
                annotation.BeginAutoRegion(label);
                StatusLine.Text = T("请在画布上拖出一个框，圈住要分割的目标。", "Drag a box around the object to segment.");
            }
            return;
        }
        if (dialog.Prompt is not null) lastAutoPrompt = dialog.Prompt;
        if (dialog.Model is not null) lastAutoModel = dialog.Model;
        await RunAutoAnnotationAsync(dialog.Model, dialog.Prompt, dialog.Confidence);
    }

    private async Task RunAutoAnnotationAsync(string? model, string? prompt, double confidence, AutoAnnotationRegion? region = null,
        AutoAnnotationStroke? stroke = null)
    {
        if (environment is not { } installed || project is not { } current || annotation.CurrentImage is not { } image) return;
        var device = CurrentDevice;
        await DoAsync(Activity.AutoAnnotation, async ct =>
        {
            AutoAnnotationResult result;
            try
            {
                result = await YoloRunner.AnnotateAsync(installed, device, current.Task, current.GetImagePath(image), model, prompt,
                    confidence, message => _ = Dispatcher.InvokeAsync(() =>
                    {
                        if (activity == Activity.AutoAnnotation && !string.IsNullOrWhiteSpace(message)) StatusLine.Text = message;
                    }), ct, region, stroke, preparedGestureModel);
            }
            catch (Exception) when (region is not null || stroke is not null)
            {
                if (preparedGestureModel?.Alive != true || ct.IsCancellationRequested)
                {
                    ReleaseGesture();
                    annotation.CancelAutoGesture();
                }
                throw;
            }
            ct.ThrowIfCancellationRequested();
            var review = annotation.PreviewAutoAnnotations(result);
            if (review.Proposed > 0)
            {
                StatusLine.Text = T($"已生成 {review.Proposed} 个候选{(review.Skipped > 0 ? $"，略过 {review.Skipped} 个" : "")}。确认后点击「应用所选」。",
                    $"Generated {review.Proposed} suggestion(s).{(review.Skipped > 0 ? $" Skipped {review.Skipped}." : "")} Review them, then click Apply selected.");
            }
            else
            {
                StatusLine.Text = review.Skipped > 0 ? T($"没有可应用的新候选，略过了 {review.Skipped} 个结果。",
                    $"No new suggestions to apply. Skipped {review.Skipped} result(s).") : stroke is not null
                    ? T("没有找到目标。请换到目标内部另一处划一小段。", "No object found. Try a short stroke inside a different part of the object.")
                    : T("没有识别到目标。", "No objects found.");
            }
        });

        if (stroke is not null && IsActive && !updateDialogOpen && annotation.Surface.IsVisible && annotation.Surface.IsEnabled)
            annotation.Surface.Focus();
    }
}
