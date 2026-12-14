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
    private int originalIndex;
    private ListBoxItem? movingRow;
    private System.Windows.Threading.DispatcherTimer? edgeScroll;
    private System.Collections.ObjectModel.ObservableCollection<TrainingRun> VisibleModels =>
        (System.Collections.ObjectModel.ObservableCollection<TrainingRun>)ProjectModelsList.ItemsSource;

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
        originalIndex = VisibleModels.IndexOf(run);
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
        if (!sorting)
        {
            sorting = true;
            ProjectModelsList.Cursor = Cursors.SizeNS;
            edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(140) };
            edgeScroll.Tick += ScrollDuringDrag;
            edgeScroll.Start();
        }
        PreviewModel(point);
    }

    private void ScrollDuringDrag(object? sender, EventArgs e)
    {
        var point = Mouse.GetPosition(ProjectModelsList);
        if (!InModelList(point) || ModelScroll() is not { } scroll) return;
        if (point.Y < 18) scroll.LineUp();
        else if (point.Y > ProjectModelsList.ActualHeight - 18) scroll.LineDown();
        else return;
        ProjectModelsList.UpdateLayout();
        PreviewModel(point);
    }

    private bool InModelList(Point point) => new Rect(ProjectModelsList.RenderSize).Contains(point);

    private void PreviewModel(Point point)
    {
        if (pressedModel == null || !InModelList(point)) return;
        int from = VisibleModels.IndexOf(pressedModel);
        if (from < 0) return;
        int to = from;
        var row = ModelRow(point, true);
        if (row?.Content is TrainingRun target)
        {
            int index = VisibleModels.IndexOf(target);
            double y = ProjectModelsList.TranslatePoint(point, row).Y;
            // Only move after crossing the neighbour's midpoint. The new slot then stays stable.
            if (index < from) to = index + (y > row.ActualHeight / 2 ? 1 : 0);
            if (index > from) to = index - (y < row.ActualHeight / 2 ? 1 : 0);
        }
        else if (ProjectModelsList.ItemContainerGenerator.ContainerFromIndex(VisibleModels.Count - 1) is ListBoxItem last &&
                 ProjectModelsList.TranslatePoint(point, last).Y >= last.ActualHeight)
            to = VisibleModels.Count - 1;
        if (from != to)
        {
            VisibleModels.Move(from, to);
            ProjectModelsList.UpdateLayout();
        }
        movingRow?.ClearValue(TagProperty);
        movingRow = ProjectModelsList.ItemContainerGenerator.ContainerFromIndex(to) as ListBoxItem;
        if (movingRow != null) movingRow.Tag = "moving";
        ProjectModelCount.Text = T($"移动到第 {to + 1} 位 · Esc 取消", $"Position {to + 1} · Esc to cancel");
    }

    private void ModelCaptureLost(object sender, MouseEventArgs e)
    {
        if (!ProjectModelsList.IsMouseCaptured) FinishModelDrag(false);
    }

    private void FinishModelDrag(bool commit)
    {
        if (pressedModel is not { } run) return;
        pressedModel = null;
        edgeScroll?.Stop();
        edgeScroll = null;
        movingRow?.ClearValue(TagProperty);
        movingRow = null;
        ProjectModelsList.ClearValue(CursorProperty);
        if (!sorting) return;
        sorting = false;
        int current = VisibleModels.IndexOf(run);
        if (commit && !IsBusy && current >= 0 && current != originalIndex &&
            ProjectManagerList.SelectedItem is AnnotationProject owner)
        {
            SaveModelOrder(run, owner);
            return;
        }
        if (current >= 0 && current != originalIndex) VisibleModels.Move(current, originalIndex);
        RefreshModelCount();
    }

    private void RefreshModelCount()
    {
        var owner = ProjectManagerList.SelectedItem as AnnotationProject;
        int count = ProjectModelsList.Items.Count;
        ProjectModelCount.Text = owner == null ? "" : T($"{owner.Name} · {count} 个模型",
            $"{owner.Name} · {count} {(count == 1 ? "model" : "models")}");
    }

    private void ModelUp(object sender, MouseButtonEventArgs e)
    {
        if (pressedModel is not { } run) return;
        var point = e.GetPosition(ProjectModelsList);
        bool click = !sorting && Equals(ModelRow(point, true)?.Content, run);
        bool commit = sorting && InModelList(point);
        FinishModelDrag(commit);
        ProjectModelsList.ReleaseMouseCapture();
        e.Handled = true;
        if (click) ProjectModelsList.SelectedItem = Equals(ProjectModelsList.SelectedItem, run) ? null : run;
    }

    private void SaveModelOrder(TrainingRun run, AnnotationProject owner)
    {
        var visible = VisibleModels;
        var keys = visible.Select(m => m.Key).ToHashSet();
        var reordered = new Queue<TrainingRun>(visible);
        var previous = owner.ModelOrder;
        owner.ModelOrder = OrderedModels(owner).Select(m => keys.Contains(m.Key) ? reordered.Dequeue().Key : m.Key).ToList();
        try { owner.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            owner.ModelOrder = previous;
            RefreshProjectModels(true);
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
        if (pressedModel != null || ModelRow(e.GetPosition(ProjectModelsList), true)?.Content is not TrainingRun run) return;
        e.Handled = true;
        OpenModelMenu(run);
    }

    private ContextMenu OpenModelMenu(TrainingRun run)
    {
        ProjectModelsList.SelectedItem = run;
        var menu = new ContextMenu { PlacementTarget = ProjectModelsList, Tag = run.Title,
            Style = (Style)FindResource("ModelMenuSurface") };
        void Add(string text, Button action, string glyph, bool danger = false)
        {
            var item = new MenuItem { Header = text, Style = (Style)FindResource("ModelCommand"), Tag = danger ? "delete" : "", IsEnabled = action.IsEnabled,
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
        Add(run.FavoriteAction, star, run.Details?.Favorite == true ? "\uE735" : "\uE734");
        Add((string)MarkBest.Content, MarkBest, "\uE73E");
        Add(T("编辑名称和备注", "Edit name and notes"), EditModel, "\uE70F");
        menu.Items.Add(new Separator { Style = (Style)FindResource("ModelDivider") });
        Add(T("用于识别", "Predict"), UseProjectModelButton, "\uE768");
        Add(T("训练报告", "Report"), ProjectModelReportButton, "\uE9D2");
        Add(T("模型对比", "Compare models"), CompareModels, "\uE8A9");
        Add(T("打开训练目录", "Open run folder"), OpenProjectModelFolderButton, "\uE8B7");
        menu.Items.Add(new Separator { Style = (Style)FindResource("ModelDivider") });
        Add(T("删除模型", "Delete model"), DeleteProjectModelButton, "\uE74D", true);
        void Dismiss(object? sender, EventArgs e) => menu.IsOpen = false;
        Closed += Dismiss;
        menu.Closed += (_, _) => Closed -= Dismiss;
        menu.IsOpen = true;
        return menu;
    }
}
