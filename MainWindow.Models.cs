using System.Windows;
using System.Windows.Controls;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private void CompareModels_Click(object sender, RoutedEventArgs e)
    {
        var models = ProjectModelsList.Items.Cast<TrainingRun>().ToArray();
        if (IsBusy || models.Length < 2) return;
        capturing = true;
        try
        {
            new ModelComparisonDialog(models, ProjectModelsList.SelectedItem as TrainingRun, environment, CurrentDevice)
                { Owner = this }.ShowDialog();
        }
        finally { capturing = false; }
    }

    private sealed class ModelInfoWindow : DialogWindow { }
    private void EditModel_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || ProjectManagerList.SelectedItem is not AnnotationProject owner ||
            ProjectModelsList.SelectedItem is not TrainingRun run) return;
        var panel = new StackPanel { Margin = new Thickness(22) };
        var dialog = new ModelInfoWindow { Owner = this, Title = T("编辑模型信息", "Edit model info"),
            Width = 510, SizeToContent = SizeToContent.Height, Content = panel };
        var name = new TextBox { MaxLength = 64, Text = run.Details?.Name ?? "" };
        var notes = new TextBox { MaxLength = 1200, Text = run.Details?.Notes ?? "", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 100 };
        var favorite = new CheckBox { Content = T("收藏", "Favorite"), IsChecked = run.Details?.Favorite == true };
        var best = new CheckBox { Content = T("设为项目最佳（替换原标记）", "Project best (replaces previous mark)"),
            IsChecked = run.Best, Margin = new Thickness(18, 0, 0, 0) };
        panel.Children.Add(new Label { Content = T("显示名称 · 留空恢复默认，不改动权重文件", "Display name · Leave blank for default. File stays unchanged."), Target = name });
        panel.Children.Add(name);
        panel.Children.Add(new Label { Content = T("备注", "Notes"), Target = notes });
        panel.Children.Add(notes);
        panel.Children.Add(new WrapPanel { Margin = new Thickness(0, 16, 0, 20), Children = { favorite, best } });
        var save = new Button { Content = T("保存", "Save"), Style = (Style)FindResource("PrimaryButton") };
        var cancel = new Button { Content = T("取消", "Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, save } });
        save.Click += (_, _) =>
        {
            var previous = owner.ModelInfo;
            var oldBest = owner.BestModel;
            owner.ModelInfo = new(previous) { [run.Key] = new(name.Text.Trim(), notes.Text.Trim(), favorite.IsChecked == true) };
            owner.BestModel = best.IsChecked == true ? run.Key : run.Best ? null : oldBest;
            try { owner.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                owner.ModelInfo = previous;
                owner.BestModel = oldBest;
                MessageDialog.ShowNotice(dialog, T("保存失败", "Save failed"), ex.Message, true);
                return;
            }
            dialog.DialogResult = true;
        };
        capturing = true;
        try { if (dialog.ShowDialog() == true) RefreshHistory(selectNewestIfMissing: false); }
        finally { capturing = false; }
    }
}
