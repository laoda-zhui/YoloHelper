using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

public partial class MainWindow
{
    private sealed class DragPreview : Adorner
    {
        private readonly BitmapSource snapshot;
        private readonly Point grip;
        private readonly TranslateTransform position = new();

        internal DragPreview(ListBox list, ListBoxItem row, Point pointer) : base(list)
        {
            IsHitTestVisible = false;
            grip = list.TranslatePoint(pointer, row);
            var dpi = VisualTreeHelper.GetDpi(row);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(row.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(row.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            // Capture the template root. The container itself includes its offset in the scrolling list.
            row.ApplyTemplate();
            bitmap.Render((Visual)VisualTreeHelper.GetChild(row, 0));
            bitmap.Freeze();
            snapshot = bitmap;

            Opacity = .88;
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 4,
                Color = Color.FromRgb(29, 44, 84), Opacity = .28 };
        }

        internal void Follow(Point pointer)
        {
            position.X = pointer.X - grip.X;
            position.Y = pointer.Y - grip.Y;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var bounds = new Rect(0, 0, snapshot.Width, snapshot.Height);
            dc.PushTransform(position);
            dc.DrawRoundedRectangle((Brush)FindResource("SurfaceBrush"), null, bounds, 7, 7);
            dc.DrawImage(snapshot, bounds);
            dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("Accent"), 1), bounds, 7, 7);
            dc.Pop();
        }
    }

    private DragPreview? preview;
    private AdornerLayer? previewLayer;

    private void LiftModel()
    {
        if (ProjectModelsList.ItemContainerGenerator.ContainerFromIndex(originalIndex) is not ListBoxItem row ||
            AdornerLayer.GetAdornerLayer(ProjectModelsList) is not { } layer) return;
        preview = new DragPreview(ProjectModelsList, row, pressPoint);
        previewLayer = layer;
        layer.Add(preview);
    }

    private IEnumerable<ListBoxItem> RenderedRows()
    {
        foreach (var child in FindPanel(ProjectModelsList)?.Children.OfType<ListBoxItem>() ?? [])
            yield return child;

        static Panel? FindPanel(DependencyObject node)
        {
            if (node is Panel { IsItemsHost: true } host) return host;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindPanel(VisualTreeHelper.GetChild(node, i)) is { } result) return result;
            return null;
        }
    }

    private void SlideModels(int from, int to)
    {
        // Measure the current visual positions, including any unfinished slide.
        var old = new Dictionary<TrainingRun, double>();
        foreach (var row in RenderedRows())
            if (row.Content is TrainingRun run && run != pressedModel)
                old[run] = row.TranslatePoint(default, ProjectModelsList).Y;
        VisibleModels.Move(from, to);
        ProjectModelsList.UpdateLayout();
        foreach (var row in RenderedRows())
        {
            row.ClearValue(RenderTransformProperty);
            if (!SystemParameters.ClientAreaAnimation || row.Content is not TrainingRun run || !old.TryGetValue(run, out var y)) continue;
            var offset = y - row.TranslatePoint(default, ProjectModelsList).Y;
            if (Math.Abs(offset) < .5) continue;
            var shift = new TranslateTransform();
            row.RenderTransform = shift;
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(165))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }

    private TrainingRun? pressedModel;
    private Point pressPoint;
    private bool sorting;
    private int originalIndex;
    private ListBoxItem? movingRow;
    private System.Windows.Threading.DispatcherTimer? edgeScroll;
    private System.Collections.ObjectModel.ObservableCollection<TrainingRun> VisibleModels =>
        (System.Collections.ObjectModel.ObservableCollection<TrainingRun>)ProjectModelsList.ItemsSource;

    private IEnumerable<TrainingRun> ProjectModels(AnnotationProject owner) =>
        trainingRuns.Where(m => string.Equals(m.ProjectDirectory, owner.DirectoryPath, StringComparison.OrdinalIgnoreCase));

    private TrainingRun[] OrderedModels(AnnotationProject? owner)
    {
        if (owner == null) return [];
        var ranks = owner.ModelOrder.Distinct().Select((key, index) => (key, index)).ToDictionary(x => x.key, x => x.index);
        return ProjectModels(owner).OrderBy(m => ranks.GetValueOrDefault(m.Key, -1)).ToArray();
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
            LiftModel();
            ProjectModelsList.Cursor = Cursors.Hand;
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
        preview?.Follow(point);
        if (pressedModel == null || !InModelList(point)) return;
        int from = VisibleModels.IndexOf(pressedModel);
        if (from < 0) return;
        int to = from;
        // Hit-test layout slots, never the animating pixels.
        foreach (var row in RenderedRows())
        {
            int index = ProjectModelsList.ItemContainerGenerator.IndexFromContainer(row);
            if (index < 0 || index == from) continue;
            double middle = row.TranslatePoint(default, ProjectModelsList).Y -
                ((row.RenderTransform as TranslateTransform)?.Y ?? 0) + row.ActualHeight / 2;
            if (index < from && point.Y < middle) to = Math.Min(to, index);
            if (index > from && point.Y > middle) to = Math.Max(to, index);
        }
        if (from != to) SlideModels(from, to);
        var slot = ProjectModelsList.ItemContainerGenerator.ContainerFromIndex(to) as ListBoxItem;
        if (movingRow != slot)
        {
            movingRow?.ClearValue(TagProperty);
            movingRow = slot;
            if (slot != null) slot.Tag = preview == null ? "moving" : "placeholder";
        }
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
        if (preview != null) previewLayer?.Remove(preview);
        preview = null;
        previewLayer = null;
        if (sorting)
            foreach (var item in RenderedRows()) item.ClearValue(RenderTransformProperty);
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
        if ((e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) && ProjectModelsList.SelectedItem is TrainingRun run)
        {
            OpenModelMenu(run, keyboard: true);
            e.Handled = true;
        }
    }

    private void ModelMenu(object sender, MouseButtonEventArgs e)
    {
        if (pressedModel != null || ModelRow(e.GetPosition(ProjectModelsList), true)?.Content is not TrainingRun run) return;
        e.Handled = true;
        OpenModelMenu(run);
    }

    private ContextMenu OpenModelMenu(TrainingRun run, bool keyboard = false)
    {
        ProjectModelsList.SelectedItem = run;
        return OpenListMenu(ProjectModelsList, run, run.Title, keyboard);
    }

    private void ProjectMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(ProjectManagerList, source) is not ListBoxItem { Content: AnnotationProject selected }) return;
        e.Handled = true;
        ProjectManagerList.SelectedItem = selected;
        OpenListMenu(ProjectManagerList, selected, selected.Name);
    }

    private void ProjectKeys(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) &&
            ProjectManagerList.SelectedItem is AnnotationProject selected)
        {
            e.Handled = true;
            OpenListMenu(ProjectManagerList, selected, selected.Name, keyboard: true);
        }
    }

    private ContextMenu OpenListMenu(ListBox list, object selection, string title, bool keyboard = false)
    {
        var menu = new ContextMenu { PlacementTarget = list, Tag = title,
            Style = (Style)FindResource("ModelMenuSurface") };
        void Add(string text, Button action, string glyph, bool danger = false)
        {
            var item = new MenuItem { Header = text, Style = (Style)FindResource("ModelCommand"), Tag = danger ? "delete" : "", IsEnabled = action.IsEnabled,
                Foreground = (Brush)FindResource(danger ? "Danger" : "Ink"),
                Icon = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = glyph } };
            item.Click += (_, _) =>
            {
                if (action.IsEnabled && ReferenceEquals(list.SelectedItem, selection))
                    action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            menu.Items.Add(item);
        }
        if (keyboard)
        {
            menu.PlacementTarget = list.ItemContainerGenerator.ContainerFromItem(selection) as UIElement ?? list;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
        }
        if (selection is AnnotationProject)
        {
            ProjectModelsList.SelectedIndex = -1;
            Add(T("标注图片", "Annotate images"), ProjectAnnotateButton, "\uE70F");
            Add(T("训练模型", "Train model"), ProjectTrainButton, "\uE768");
            Add(T("模型对比", "Compare models"), CompareModels, "\uE8A9");
            menu.Items.Add(new Separator { Style = (Style)FindResource("ModelDivider") });
            Add(T("打开项目目录", "Open project folder"), ProjectFolderButton, "\uE8B7");
            Add(T("打开图片目录", "Open images folder"), ProjectImagesButton, "\uEB9F");
            Add(T("打开训练目录", "Open training folder"), ProjectRunsButton, "\uE9D2");
            var backup = new Button { IsEnabled = StorageButton.IsEnabled };
            backup.Click += (_, _) => OpenStorage(true);
            Add(T("备份与恢复", "Backup and restore"), backup, "\uE74E");
            menu.Items.Add(new Separator { Style = (Style)FindResource("ModelDivider") });
            Add(T("删除项目", "Delete project"), DeleteManagedProjectButton, "\uE74D", true);
        }
        else if (selection is TrainingRun run)
        {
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
        }
        void Dismiss(object? sender, EventArgs e) => menu.IsOpen = false;
        Closed += Dismiss;
        menu.Closed += (_, _) => Closed -= Dismiss;
        menu.IsOpen = true;
        return menu;
    }
}
