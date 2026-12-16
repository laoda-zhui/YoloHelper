using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private TrainingRun? RecentRun(AnnotationProject? selected) =>
        selected is null ? trainingRuns.FirstOrDefault() :
        trainingRuns.FirstOrDefault(run => string.Equals(run.ProjectDirectory, selected.DirectoryPath, StringComparison.OrdinalIgnoreCase));

    private void ProjectManager_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !synchronizing) RefreshProjectModels();
    }

    private void RefreshProjectModels(bool preserveSelection = false)
    {
        var previous = preserveSelection ? ProjectModelsList.SelectedItem as TrainingRun : null;
        var selected = ProjectManagerList.SelectedItem as AnnotationProject;
        var all = OrderedModels(selected);
        int count = all.Count(m => m.Details?.Favorite == true);
        OnlyFavorites.Content = T($"只看收藏 ({count})", $"Favorites ({count})");
        if (!preserveSelection) OnlyFavorites.IsChecked = false;
        var models = OnlyFavorites.IsChecked == true ? all.Where(m => m.Details?.Favorite == true).ToArray() : all;
        var wasSynchronizing = synchronizing;
        synchronizing = true;
        if (pressedModel != null) ProjectModelsList.ReleaseMouseCapture();
        ProjectModelsList.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<TrainingRun>(models);
        ProjectModelsList.SelectedItem = previous is null ? null : models.FirstOrDefault(run =>
            string.Equals(run.WeightPath, previous.WeightPath, StringComparison.OrdinalIgnoreCase));
        synchronizing = wasSynchronizing;
        RefreshModelCount();
        ProjectModelsEmpty.Text = selected is null
            ? T("从左侧选择一个项目。", "Select a project on the left.")
            : OnlyFavorites.IsChecked == true ? T("暂无收藏，点击星星添加。", "Click a star to add favorites.")
            : T("该项目还没有训练好的模型。", "This project has no trained models yet.");
        ProjectModelsEmpty.Visibility = models.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshProjectManagement();
    }

    private void ProjectModels_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !synchronizing) RefreshProjectManagement();
    }

    private void RefreshProjectManagement()
    {
        if (ProjectsPage.Visibility != Visibility.Visible) return;
        var selected = ProjectManagerList.SelectedItem as AnnotationProject;
        var run = ProjectModelsList.SelectedItem as TrainingRun;
        var hasProject = selected is not null;
        var hasWorkspace = settings.Root.Length > 0;
        ProjectDetails.Visibility = hasProject && run is null ? Visibility.Visible : Visibility.Collapsed;
        ProjectModelDetails.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        if (run is not null)
        {
            ProjectModelName.Text = run.Title;
            MarkBest.Content = run.Best ? T("取消最佳", "Unmark best") : T("设为最佳", "Set as best");
            MarkBest.ToolTip = T("每个项目可指定一个最佳模型。", "Only one model per project can be marked best.");
            ProjectModelSummary.Text = $"{selected?.Name} · {TrainingRun.TaskName(run.Task)} · {run.FinishedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}";
            ProjectModelPath.Text = run.WeightPath;
            ProjectNotes.Text = string.IsNullOrWhiteSpace(run.Details?.Notes) ?
                T("还没有备注。可以记录训练条件或测试表现。", "Add training conditions or test results here.") : run.Details.Notes;
        }
        CompareModels.IsEnabled = !IsBusy && OrderedModels(selected).Length >= 2;
        MarkBest.IsEnabled = EditModel.IsEnabled = !IsBusy && run != null;
        ProjectAnnotateButton.IsEnabled = ProjectTrainButton.IsEnabled = DeleteManagedProjectButton.IsEnabled = hasProject && !IsBusy;
        ProjectFolderButton.IsEnabled = ProjectMetadataButton.IsEnabled = ProjectImagesButton.IsEnabled =
            ProjectRunsButton.IsEnabled = ProjectPredictionsButton.IsEnabled =
                hasProject && activity is not (Activity.DeleteProject or Activity.DeleteTrainingRun);
        StorageButton.IsEnabled = ManagerNewProjectButton.IsEnabled = hasWorkspace && !IsBusy;
        ProjectsRootButton.IsEnabled = hasWorkspace;
        ProjectManagerName.Text = selected?.Name ?? "";
        ProjectManagerPath.Text = selected?.DirectoryPath ?? "";
        RefreshTrainingReportButtons();
        if (selected is null)
        {
            ProjectManagerSummary.Text = "";
            return;
        }
        int labeled = selected.Images.Count(image => image.IsNegative || image.Annotations.Count > 0);
        string task = TrainingRun.TaskName(selected.Task);
        ProjectManagerSummary.Text = T($"{task} · {selected.Images.Count} 张图片 · {labeled} 张已标注或负样本",
            $"{task} · {selected.Images.Count} images · {labeled} labeled or negative");
    }

    private void Storage_Click(object sender, RoutedEventArgs e) => OpenStorage(false);

    private void OpenStorage(bool backup)
    {
        if (IsBusy || settings.Root.Length == 0) return;
        var dialog = new StorageDialog(settings.Root, projects, ProjectManagerList.SelectedItem as AnnotationProject, settings) { Owner = this };
        if (backup) dialog.BackupTab.IsChecked = true;
        if (dialog.ShowDialog() != true || dialog.Restored is not { } restored) return;
        projects = projects.Append(restored).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        BindProjects(annotation.HasUnfinishedWork ? project : restored);
        ProjectManagerList.SelectedItem = restored;
        RefreshHistory();
        RefreshProjectModels();
        ShowSuccess(T($"已恢复项目 · {restored.Name}", $"Restored · {restored.Name}"));
    }

    private void BackToProject_Click(object sender, RoutedEventArgs e) => ProjectModelsList.SelectedIndex = -1;

    private void UseProjectModel_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartPrediction || ProjectModelsList.SelectedItem is not TrainingRun run) return;
        if (!File.Exists(run.WeightPath))
        {
            ShowError(T("模型文件已移动，请重新选择。", "The model file has moved. Select it again."));
            return;
        }
        History.SelectedItem = run;
        Navigate("predict");
    }

    private async void ProjectModelReport_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectModelsList.SelectedItem is TrainingRun run) await ShowTrainingReportAsync(run);
    }

    private void OpenProjectModelFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!IsBusy && ProjectModelsList.SelectedItem is TrainingRun run) OpenInWindows(run.OutputDirectory);
    }

    private async void DeleteProjectModel_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectModelsList.SelectedItem is TrainingRun run) await DeleteTrainingRunAsync(run);
    }

    private bool ConfirmProjectSwitch() => !annotation.HasUnfinishedWork ||
        MessageDialog.Confirm(this, T("切换项目", "Switch project"),
            T("当前还有未完成的标注或未应用的候选。要放弃并切换项目吗？",
                "The current project has unfinished annotations or unapplied suggestions. Discard them and switch projects?"),
            T("放弃并切换", "Discard and switch"));

    private void AnnotateProject_Click(object sender, RoutedEventArgs e) => OpenManagedProject("label");

    private void TrainProject_Click(object sender, RoutedEventArgs e) => OpenManagedProject("train");

    private async void DeleteManagedProjectClick(object sender, RoutedEventArgs e)
    {
        if (IsBusy || capturing || ProjectManagerList.SelectedItem is not AnnotationProject selected) return;
        var dialog = new DeleteProjectDialog(selected.Name, selected.DirectoryPath) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var store = new ProjectStore(settings.Root);
        await DoAsync(Activity.DeleteProject, async _ =>
        {
            string? cleanupWarning = await Task.Run(() => store.Delete(selected));
            projects = projects.Where(item => !ReferenceEquals(item, selected)).ToArray();
            annotation.ForgetImageRemovalHistory(selected);
            ClearDeletedPredictionPaths(selected.DirectoryPath);
            BindProjects(ReferenceEquals(project, selected) ? projects.FirstOrDefault() : project);
            RefreshHistory();
            StatusLine.Text = cleanupWarning ?? T($"已删除项目“{selected.Name}”。", $"Deleted project “{selected.Name}”.");
            if (cleanupWarning is not null && !closeAfterOperation) ShowError(cleanupWarning);
        });
    }

    private void ClearDeletedPredictionPaths(string directory)
    {
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        bool WasDeleted(string? path) => path is not null &&
            Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        if (WasDeleted(modelPath))
        {
            modelPath = null;
            lastLiveOptions = null;
            ModelPathHint.Text = T("从训练历史选择一个模型，或指定本地 .pt 文件。", "Choose a model from training history or browse for a local .pt file.");
            ModelPathHint.ToolTip = null;
        }

        bool pictureDeleted = WasDeleted(picturePath);
        if (pictureDeleted) picturePath = null;
        if (!WasDeleted(resultPath) && !(resultPath is null && pictureDeleted)) return;

        ResetPreview();
        PredictionImage.Source = null;
        NoPrediction.Visibility = Visibility.Visible;
        PredictDetails.Text = "";
        if (picturePath is { } image)
        {
            try { PreviewPicture(image); }
            catch (Exception error) { picturePath = null; PredictDetails.Text = error.Message; }
        }
    }

    private void OpenManagedProject(string page)
    {
        if (IsBusy || ProjectManagerList.SelectedItem is not AnnotationProject selected ||
            !ReferenceEquals(selected, project) && !ConfirmProjectSwitch()) return;
        SelectProject(selected);
        Navigate(page);
    }

    private void OpenProjectsRoot_Click(object sender, RoutedEventArgs e)
    {
        if (settings.Root.Length == 0) return;
        OpenFolder(Path.Combine(settings.Root, "projects"));
    }

    private void OpenProjectFolder_Click(object sender, RoutedEventArgs e) => OpenProjectPath("");
    private void OpenProjectImages_Click(object sender, RoutedEventArgs e) => OpenProjectPath("images");
    private void OpenProjectRuns_Click(object sender, RoutedEventArgs e) => OpenProjectPath("runs");
    private void OpenProjectPredictions_Click(object sender, RoutedEventArgs e) => OpenProjectPath("predictions");
    private void OpenProjectMetadata_Click(object sender, RoutedEventArgs e) => OpenProjectPath(AnnotationProject.MetadataFile);

    private void OpenProjectPath(string entry)
    {
        if (ProjectManagerList.SelectedItem is not AnnotationProject selected) return;
        string metadata = Path.Combine(selected.DirectoryPath, AnnotationProject.MetadataFile);
        if (!File.Exists(metadata))
        {
            ShowError(T("找不到项目文件。请确认项目目录仍在原处。", "The project file is missing. Check that the project folder is still in place."));
            return;
        }
        if (entry == AnnotationProject.MetadataFile) OpenInWindows(metadata);
        else OpenFolder(Path.Combine(selected.DirectoryPath, entry));
    }

    private void OpenFolder(string path)
    {
        try { OpenInWindows(Directory.CreateDirectory(path).FullName); }
        catch (Exception error) { ShowError(error.Message); }
    }
}
