using System.Windows;
using Microsoft.Win32;
using YoloStudio.Data;

namespace YoloStudio;

public partial class MainWindow
{
    private async void ImportDataset_Click(object sender, RoutedEventArgs e)
    {
        if (operation is not null || capturing || project is not { } selected) return;
        if (annotation.HasUnfinishedWork)
        {
            ShowError(T("请先完成或取消当前标注，再导入数据集。", "Finish or cancel the current annotation before importing a dataset."));
            return;
        }

        var picker = new OpenFolderDialog { Title = T("选择包含 data.yaml 的 YoloHelper 导出目录", "Choose the YoloHelper export folder containing data.yaml") };
        if (picker.ShowDialog(this) != true) return;
        string source = picker.FolderName;
        string destination = DatasetImporter.DestinationFor(selected);
        var dialog = new DatasetImportDialog(selected.Name, source, destination) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        ImportDatasetProgressText.Text = T("正在检查数据集…", "Checking dataset…");
        ImportDatasetProgress.Value = 0;
        ImportDatasetProgress.IsIndeterminate = true;
        ImportDatasetCancelButton.IsEnabled = true;
        string workspace = settings.Root;
        await DoAsync(Activity.ImportDataset, async token =>
        {
            var progress = new Progress<DatasetImportProgress>(step =>
            {
                if (operation?.Token != token) return;
                ImportDatasetProgress.IsIndeterminate = step.Percent is null;
                ImportDatasetProgress.Value = step.Percent ?? 0;
                ImportDatasetProgressText.Text = step.Percent is int percent ? $"{step.Stage} · {percent}%" : step.Stage;
                ImportDatasetCancelButton.IsEnabled = step.Percent is null or < 95;
            });
            var imported = await Task.Run(() => DatasetImporter.Import(selected, workspace, source, destination, progress, token), token);
            var updated = selected.ApplyDatasetImport(imported.Snapshot);
            annotation.RefreshAfterDatasetImport(imported.FirstImage is int index ? selected.Images[index] : null, updated);
            RefreshControls();
            StatusLine.Text = T($"导入完成 · 新增 {imported.Added} 张 · 补充标注 {imported.Updated} 张 · 保留已有标注 {imported.Skipped} 张\n{destination}",
                $"Import complete · {imported.Added} added · {imported.Updated} updated · {imported.Skipped} existing labels kept\n{destination}");
            if (imported.CleanupWarning is { } warning)
            {
                StatusLine.Text += $"\n{warning}";
                if (!closeAfterOperation) ShowError(warning);
            }
            else ShowSuccess(T("数据集导入成功", "Dataset imported"));
        });
    }
}
