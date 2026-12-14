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
        panel.Children.Add(new Label { Content = T("显示名称", "Display name"), Target = name, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(name);
        panel.Children.Add(new TextBlock { Text = T("留空恢复默认名称，权重文件保持不变。", "Leave blank for default. The weights file stays unchanged."),
            Style = (Style)FindResource("Hint"), Margin = new Thickness(4, 6, 0, 16) });
        panel.Children.Add(new Label { Content = T("模型备注", "Model notes"), Target = notes, FontWeight = FontWeights.SemiBold });
        notes.Height = 135;
        notes.VerticalContentAlignment = VerticalAlignment.Top;
        panel.Children.Add(notes);
        var count = new TextBlock { Text = $"{notes.Text.Length} / 1200", HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 6, 0, 18) };
        notes.TextChanged += (_, _) => count.Text = $"{notes.Text.Length} / 1200";
        panel.Children.Add(count);
        var save = new Button { Content = T("保存", "Save"), Style = (Style)FindResource("PrimaryButton") };
        var cancel = new Button { Content = T("取消", "Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, save } });
        save.Click += (_, _) =>
        {
            if (SaveModelInfo(owner, run, new(name.Text.Trim(), notes.Text.Trim(), run.Details?.Favorite == true), owner.BestModel, dialog))
                dialog.DialogResult = true;
        };
        capturing = true;
        try { dialog.ShowDialog(); }
        finally { capturing = false; }
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (IsBusy || sender is not Button { DataContext: TrainingRun run } ||
            ProjectManagerList.SelectedItem is not AnnotationProject owner) return;
        var info = run.Details ?? new ModelDetails("", "", false);
        SaveModelInfo(owner, run, info with { Favorite = !info.Favorite }, owner.BestModel, this);
    }

    private void Best_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || ProjectManagerList.SelectedItem is not AnnotationProject owner ||
            ProjectModelsList.SelectedItem is not TrainingRun run) return;
        SaveModelInfo(owner, run, run.Details ?? new("", "", false), run.Best ? null : run.Key, this);
    }

    private bool SaveModelInfo(AnnotationProject owner, TrainingRun run, ModelDetails details, string? best, Window dialog)
    {
        var previous = owner.ModelInfo;
        var oldBest = owner.BestModel;
        owner.ModelInfo = new(previous) { [run.Key] = details };
        owner.BestModel = best;
        try { owner.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            owner.ModelInfo = previous;
            owner.BestModel = oldBest;
            MessageDialog.ShowNotice(dialog, T("保存失败", "Save failed"), ex.Message, true);
            return false;
        }
        var scroll = ProjectModelsList.Template.FindName("PART_ScrollViewer", ProjectModelsList) as ScrollViewer;
        var offset = scroll?.VerticalOffset ?? 0;
        RefreshHistory(selectNewestIfMissing: false);
        scroll?.ScrollToVerticalOffset(offset);
        return true;
    }
}
