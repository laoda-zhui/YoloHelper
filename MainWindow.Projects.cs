using System.Windows;
using System.Windows.Controls;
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
        if (ready && !synchronizing) RefreshProjectManagement();
    }

    private void RefreshProjectManagement()
    {
        if (ProjectsPage.Visibility != Visibility.Visible) return;
        var selected = ProjectManagerList.SelectedItem as AnnotationProject;
        var hasProject = selected is not null;
        var hasWorkspace = settings.Root.Length > 0;
        ProjectAnnotateButton.IsEnabled = ProjectTrainButton.IsEnabled = DeleteManagedProjectButton.IsEnabled = hasProject && operation is null;
        ProjectFolderButton.IsEnabled = ProjectMetadataButton.IsEnabled = ProjectImagesButton.IsEnabled =
            ProjectRunsButton.IsEnabled = ProjectPredictionsButton.IsEnabled = hasProject && activity != Activity.DeleteProject;
        ManagerNewProjectButton.IsEnabled = hasWorkspace && operation is null;
        ProjectsRootButton.IsEnabled = hasWorkspace;
        ProjectManagerName.Text = selected?.Name ?? "";
        ProjectManagerPath.Text = selected?.DirectoryPath ?? "";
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

    private bool ConfirmProjectSwitch() => !annotation.HasUnfinishedWork ||
        MessageBox.Show(this, T("当前还有未完成的标注或未应用的候选。要放弃并切换项目吗？",
                "The current project has unfinished annotations or unapplied suggestions. Discard them and switch projects?"),
            T("切换项目", "Switch project"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void AnnotateProject_Click(object sender, RoutedEventArgs e) => OpenManagedProject("label");

    private void TrainProject_Click(object sender, RoutedEventArgs e) => OpenManagedProject("train");

    private async void DeleteManagedProjectClick(object sender, RoutedEventArgs e)
    {
        if (operation is not null || capturing || ProjectManagerList.SelectedItem is not AnnotationProject selected) return;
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
            ModelPathHint.Text = T("从训练历史选择一个模型，或指定本地 .pt 文件。", "Choose a model from training history or browse for a local .pt file.");
            ModelPathHint.ToolTip = null;
        }

        bool pictureDeleted = WasDeleted(picturePath);
        if (pictureDeleted) picturePath = null;
        if (!WasDeleted(resultPath) && !(resultPath is null && pictureDeleted)) return;

        resultPath = null;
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
        if (operation is not null || ProjectManagerList.SelectedItem is not AnnotationProject selected ||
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
