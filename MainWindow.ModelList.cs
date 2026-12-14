using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private TrainingRun? pressedModel;
    private Point pressPoint;
    private bool sorting;
    private ListBoxItem? dropRow;

    private TrainingRun[] OrderedModels(AnnotationProject? owner)
    {
        if (owner == null) return [];
        var ranks = owner.ModelOrder.Distinct().Select((key, index) => (key, index)).ToDictionary(x => x.key, x => x.index);
        return trainingRuns.Where(m => string.Equals(m.ProjectDirectory, owner.DirectoryPath, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => ranks.GetValueOrDefault(m.Key, -1)).ToArray();
    }

    private void FilterModels_Click(object sender, RoutedEventArgs e)
    {
        RefreshProjectModels(true);
        if (ProjectModelsList.Items.Count > 0)
            ProjectModelsList.ScrollIntoView(ProjectModelsList.SelectedItem ?? ProjectModelsList.Items[0]);
    }

    private void ResetColumns(object sender, MouseButtonEventArgs e)
    {
        var cols = ProjectsPage.ColumnDefinitions;
        cols[0].Width = new GridLength(1, GridUnitType.Star);
        cols[2].Width = new GridLength(1.1, GridUnitType.Star);
        cols[4].Width = new GridLength(2.1, GridUnitType.Star);
        e.Handled = true;
    }

    private ListBoxItem? ModelRow(Point point, bool allowButton = false)
    {
        for (var node = ProjectModelsList.InputHitTest(point) as Visual; node != null && node != ProjectModelsList;
            node = VisualTreeHelper.GetParent(node) as Visual)
        {
            if (!allowButton && node is Button) return null;
            if (node is ListBoxItem row) return row;
        }
        return null;
    }

    private void ModelDown(object sender, MouseButtonEventArgs e)
    {
        pressPoint = e.GetPosition(ProjectModelsList);
        if (ModelRow(pressPoint)?.Content is not TrainingRun run) return;
        Keyboard.Focus(ProjectModelsList);
        if (!ProjectModelsList.CaptureMouse()) return;
        pressedModel = run;
        e.Handled = true;
    }

    private ScrollViewer? ModelScroll()
    {
        for (DependencyObject? element = ProjectModelsList.ItemContainerGenerator.ContainerFromItem(pressedModel ?? ProjectModelsList.SelectedItem ?? new object());
            element != null && element != ProjectModelsList; element = VisualTreeHelper.GetParent(element))
            if (element is ScrollViewer viewer) return viewer;
        return ProjectModelsList.Template.FindName("PART_ScrollViewer", ProjectModelsList) as ScrollViewer;
    }

    private void ModelMove(object sender, MouseEventArgs e)
    {
        if (pressedModel == null || e.LeftButton != MouseButtonState.Pressed || IsBusy) return;
        var point = e.GetPosition(ProjectModelsList);
        if (!sorting && (point - pressPoint).Length < SystemParameters.MinimumVerticalDragDistance) return;
        sorting = true;
        ProjectModelsList.Cursor = Cursors.SizeNS;
        if (ModelScroll() is ScrollViewer scroll)
        {
            if (point.Y < 16) scroll.LineUp();
            if (point.Y > ProjectModelsList.ActualHeight - 16) scroll.LineDown();
        }
        ClearDropRow();
        dropRow = ModelRow(point, true);
        if (dropRow == null) return;
        bool before = e.GetPosition(dropRow).Y < dropRow.ActualHeight / 2;
        dropRow.BorderBrush = (Brush)FindResource("Accent");
        dropRow.BorderThickness = before ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
    }

    private void ClearDropRow()
    {
        dropRow?.ClearValue(BorderBrushProperty);
        dropRow?.ClearValue(BorderThicknessProperty);
        dropRow = null;
    }

    private void ModelCaptureLost(object sender, MouseEventArgs e)
    {
        if (ProjectModelsList.IsMouseCaptured) return;
        ClearDropRow();
        ProjectModelsList.ClearValue(CursorProperty);
        pressedModel = null;
        sorting = false;
    }

    private void ModelUp(object sender, MouseButtonEventArgs e)
    {
        if (pressedModel is not { } run) return;
        var row = ModelRow(e.GetPosition(ProjectModelsList), true);
        bool drag = sorting;
        ProjectModelsList.ReleaseMouseCapture();
        e.Handled = true;
        if (row?.Content is not TrainingRun target) return;
        if (drag)
            MoveModel(run, target, e.GetPosition(row).Y < row.ActualHeight / 2);
        else if (target == run)
            ProjectModelsList.SelectedItem = Equals(ProjectModelsList.SelectedItem, run) ? null : run;
    }

    private void MoveModel(TrainingRun run, TrainingRun target, bool before)
    {
        if (IsBusy || run == target || ProjectManagerList.SelectedItem is not AnnotationProject owner) return;
        var visible = ProjectModelsList.Items.Cast<TrainingRun>().ToList();
        if (!visible.Contains(target) || !visible.Remove(run)) return;
        visible.Insert(visible.IndexOf(target) + (before ? 0 : 1), run);
        var keys = visible.Select(m => m.Key).ToHashSet();
        var reordered = new Queue<TrainingRun>(visible);
        var previous = owner.ModelOrder;
        owner.ModelOrder = OrderedModels(owner).Select(m => keys.Contains(m.Key) ? reordered.Dequeue().Key : m.Key).ToList();
        try { owner.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            owner.ModelOrder = previous;
            MessageDialog.ShowNotice(this, T("保存排序失败", "Could not save order"), ex.Message, true);
            return;
        }
        RefreshProjectModels(true);
        ProjectModelsList.SelectedItem = run;
        ProjectModelsList.ScrollIntoView(run);
    }

    private void ModelKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && pressedModel != null)
        {
            ProjectModelsList.ReleaseMouseCapture();
            e.Handled = true;
        }
        if (e.Key == Key.Apps && ProjectModelsList.SelectedItem is TrainingRun run)
        {
            OpenModelMenu(run);
            e.Handled = true;
        }
    }

    private void ModelMenu(object sender, MouseButtonEventArgs e)
    {
        if (ModelRow(e.GetPosition(ProjectModelsList), true)?.Content is not TrainingRun run) return;
        e.Handled = true;
        OpenModelMenu(run);
    }

    private ContextMenu OpenModelMenu(TrainingRun run)
    {
        ProjectModelsList.SelectedItem = run;
        var menu = new ContextMenu { PlacementTarget = ProjectModelsList, Background = Brushes.White,
            BorderBrush = (Brush)FindResource("Rule"), Padding = new Thickness(5), MinWidth = 182 };
        void Add(string text, Button action, string glyph, bool danger = false)
        {
            var item = new MenuItem { Header = text, Padding = new Thickness(8, 6, 12, 6), IsEnabled = action.IsEnabled,
                Foreground = (Brush)FindResource(danger ? "Danger" : "Ink"),
                Icon = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = glyph } };
            item.Click += (_, _) =>
            {
                if (action.IsEnabled && Equals(ProjectModelsList.SelectedItem, run))
                    action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            menu.Items.Add(item);
        }
        var star = new Button { DataContext = run, IsEnabled = !IsBusy };
        star.Click += Favorite_Click;
        Add(run.FavoriteAction, star, "\uE734");
        Add((string)MarkBest.Content, MarkBest, "\uE73E");
        Add(T("编辑名称和备注", "Edit name and notes"), EditModel, "\uE70F");
        menu.Items.Add(new Separator());
        Add(T("用于识别", "Predict"), UseProjectModelButton, "\uE768");
        Add(T("训练报告", "Report"), ProjectModelReportButton, "\uE9D2");
        Add(T("模型对比", "Compare models"), CompareModels, "\uE8A9");
        Add(T("打开训练目录", "Open run folder"), OpenProjectModelFolderButton, "\uE8B7");
        menu.Items.Add(new Separator());
        Add(T("删除模型", "Delete model"), DeleteProjectModelButton, "\uE74D", true);
        void Dismiss(object? sender, EventArgs e) => menu.IsOpen = false;
        Closed += Dismiss;
        menu.Closed += (_, _) => Closed -= Dismiss;
        menu.IsOpen = true;
        return menu;
    }
}
