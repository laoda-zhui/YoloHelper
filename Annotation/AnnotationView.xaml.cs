using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using YoloStudio.Data;

namespace YoloStudio.Annotation;

public partial class AnnotationView : System.Windows.Controls.UserControl
{
    private sealed record ObjectRow(ImageAnnotation Annotation, string Name, bool Shown)
    {
        public string VisibilityLabel => T($"显示标注 {Name}", $"Show annotation {Name}");
    }

    private AnnotationProject? project;
    private ProjectImage? image;
    private BitmapSource? bitmap;
    private ImageAnnotation? selected;
    private bool updatingLists;
    private bool adjusting;
    private bool UnifiedBoxEditing => project?.Task == YoloTask.Detect;
    private bool fitImage = true;
    private double zoom = 1;

    public AnnotationView()
    {
        InitializeComponent();
        IgnoreCurrent.Tag = ReviewIcons.Ignore;
        Surface.DrawContent = DrawContent;
    }

    public event EventHandler? ProjectChanged;

    public void SetProject(AnnotationProject? value)
    {
        if (ReferenceEquals(project, value))
        {
            return;
        }

        EndReview();
        batch.Clear();
        project = value;
        annotationHistory.Clear();
        hiddenAnnotations.Clear();
        Workspace.IsEnabled = value is not null;
        DrawTool.Visibility = AdjustTool.Visibility = UnifiedBoxEditing ? Visibility.Collapsed : Visibility.Visible;
        DrawTool.Content = value?.Task switch
        {
            YoloTask.Segment => T("画多边形", "Draw polygon"),
            YoloTask.Pose => T("标注关键点", "Label keypoints"),
            YoloTask.Obb => T("画旋转框", "Draw rotated box"),
            _ => T("标注", "Draw"),
        };
        PoseTools.Visibility = value?.Task == YoloTask.Pose ? Visibility.Visible : Visibility.Collapsed;
        PosePointSelection.ItemsSource = value?.KeypointNames;
        ClassName.Clear();
        SetMode(false);
        LoadImage(project?.Images.FirstOrDefault(), resetViewport: true);
    }

    internal void RefreshAfterDatasetImport(ProjectImage? preferred, IReadOnlyList<ProjectImage> updated)
    {
        foreach (ProjectImage changed in updated) annotationHistory.Remove(changed);
        if (preferred is null) RefreshLists();
        else LoadImage(preferred, resetViewport: true);
        ProjectChanged?.Invoke(this, EventArgs.Empty);
    }

    public int ImportFiles(IEnumerable<string> files)
    {
        if (project is null || !ConfirmDiscardDraft() || !ConfirmDiscardAutoCandidates())
        {
            return 0;
        }

        try
        {
            var result = project.ImportFiles(files, RemovedImageForImport());
            if (result.Added.Count > 0)
            {
                LoadImage(result.Added[0]);
                ProjectChanged?.Invoke(this, EventArgs.Empty);
            }

            Hint.Text = T($"已添加 {result.Added.Count} 张图片，跳过 {result.SkippedCount} 张。",
                $"Added {result.Added.Count} image(s). Skipped {result.SkippedCount}.");
            if (result.Errors.Count > 0)
            {
                Hint.Text += T($"无法导入 {result.Errors.Count} 张，{string.Join("，", result.Errors.Take(2))}",
                    $" Could not import {result.Errors.Count} image(s). {string.Join(" · ", result.Errors.Take(2))}");
            }

            return result.Added.Count;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Hint.Text = T($"导入失败。{exception.Message}", $"Import failed. {exception.Message}");
            return 0;
        }
    }

    private void OnAddImages(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("添加标注图片", "Choose images to annotate"),
            Filter = T("图片文件|*.png;*.jpg;*.jpeg;*.bmp", "Image files|*.png;*.jpg;*.jpeg;*.bmp"),
            Multiselect = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ImportFiles(dialog.FileNames);
        }
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("选择图片文件夹", "Choose an image folder") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            var files = Directory.EnumerateFiles(dialog.FolderName)
                .Where(ProjectImageFile.IsSupported)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            ImportFiles(files);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Hint.Text = T($"无法读取文件夹。{exception.Message}", $"Could not read the folder. {exception.Message}");
        }
    }

    private void OnImageDragOver(object sender, DragEventArgs e)
    {
        e.Effects = project is not null && ImageDropPaths(e).Any() ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnImageDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var files = ImageDropPaths(e).ToArray();
        if (files.Length > 0) ImportFiles(files);
    }

    private static IEnumerable<string> ImageDropPaths(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] paths ? paths.Where(ProjectImageFile.IsSupported) : [];

    private void LoadImage(ProjectImage? value, bool preserveImageSelection = false, bool resetViewport = false,
        bool navigating = false)
    {
        resetViewport |= !ReferenceEquals(image, value);
        ResetDraft();
        ClearAutoAnnotations();
        selected = null;
        image = value;
        bitmap = null;
        if (project is not null && image is not null)
        {
            try
            {
                using var stream = File.OpenRead(project.GetImagePath(image));
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                bitmap = decoder.Frames[0];
                bitmap.Freeze();
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                Hint.Text = T($"无法打开图片。{exception.Message}", $"Could not open the image. {exception.Message}");
            }
        }

        CanvasEmptyPanel.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        CanvasCommands.IsEnabled = image is not null;
        CanvasPrompt.Text = project is null
            ? T("请先创建或打开标注项目", "Create or open an annotation project")
            : image is null ? T("导入图片开始标注", "Import images to start") : T("图片无法预览", "Image preview unavailable");
        if (bitmap is not null)
        {
            Hint.Text = TaskHint();
        }
        else if (image is null)
        {
            Hint.Text = project is null ? "" : T("支持 JPG、PNG 和 BMP 图片。", "Supports JPG, PNG, and BMP images.");
        }

        if (resetViewport) FitImage();
        else UpdateZoom();
        RefreshLists(preserveImageSelection, navigating);
        if (!preserveImageSelection && ImageList.SelectedItem is { } selectedImage)
            ImageList.ScrollIntoView(selectedImage);
        if (!preserveImageSelection && bitmap is not null && IsVisible)
        {
            Surface.Focus();
        }
        SyncReview();
        CurrentImageChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool HasUnfinishedWork => polygon.Count > 0 || poseDraft is not null || drag is not null ||
        placingPosePoint || autoRegionClass is not null || autoStrokePoints.Count > 0 || autoCandidates.Count > 0;

    // A batch survives changing images, but leaving the project clears the entire queue.
    internal bool HasPendingProjectWork => HasUnfinishedWork || HasBatch;

    private bool ConfirmDiscardDraft() =>
        (polygon.Count == 0 && poseDraft is null)
        || Confirm(T("当前形状尚未完成。要放弃这次标注吗？", "Discard the unfinished annotation?"));

    private bool Confirm(string message, string? action = null) => MessageDialog.Confirm(Window.GetWindow(this),
        T("标注工作台", "Annotation workspace"), message, action ?? T("放弃", "Discard"));

    internal void ShowImage(ProjectImage? value, bool preserveImageSelection = false)
    {
        if (ReferenceEquals(value, image))
        {
            return;
        }

        if (ConfirmDiscardDraft() && ConfirmDiscardAutoCandidates())
        {
            var strokeClass = autoStrokePoints.Count == 0 && autoCandidates.Count == 0 ? autoStrokeClass : null;
            LoadImage(value, preserveImageSelection, navigating: true);
            if (bitmap is not null && strokeClass is not null)
            {
                autoStrokeClass = strokeClass;
                Hint.Text = AutoStrokeHint();
            }
        }
        else
        {
            RefreshLists(preserveImageSelection: false);
        }
    }

    private void OnImageSelected(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (updatingLists) return;
        UpdateImageActions();
        if (ImageList.SelectedItems.Count == 1 && ImageList.SelectedItem is ImageRow row &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
            ShowImage(row.Image, preserveImageSelection: true);
    }

    private void MoveImage(int offset)
    {
        if (project is null || project.Images.Count == 0)
        {
            return;
        }

        if (ReviewActive)
        {
            MoveReview(offset);
            return;
        }
        var index = image is null ? 0 : Math.Clamp(project.Images.IndexOf(image) + offset, 0, project.Images.Count - 1);
        ShowImage(project.Images[index]);
    }

    private void OnPreviousImage(object sender, RoutedEventArgs e) => MoveImage(-1);

    private void OnNextImage(object sender, RoutedEventArgs e) => MoveImage(1);

    private void OnFindUnlabeled(object sender, RoutedEventArgs e) => FindUnlabeled();

    private void FindUnlabeled()
    {
        if (project is null || project.Images.Count == 0)
        {
            return;
        }

        var start = image is null ? 0 : project.Images.IndexOf(image) + 1;
        var target = project.Images.Skip(start).Concat(project.Images.Take(start))
            .FirstOrDefault(item => item.Annotations.Count == 0 && !item.IsNegative);
        if (target is null)
        {
            Hint.Text = T("全部图片已标注或已确认为负样本。", "All images are annotated or marked as negative samples.");
            return;
        }

        ShowImage(target);
    }

    private void OnClassNameKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddCategory();
            e.Handled = true;
        }
    }

    private void OnAddClass(object sender, RoutedEventArgs e) => AddCategory();

    private void AddCategory()
    {
        if (project is null)
        {
            return;
        }

        LabelCategory category;
        try
        {
            category = project.AddCategory(ClassName.Text);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            Hint.Text = exception.Message;
            return;
        }

        if (Commit(() => { }, () => project.Categories.Remove(category)))
        {
            ClassName.Clear();
            ClassList.SelectedItem = category;
        }
    }

    private void OnRenameClass(object sender, RoutedEventArgs e)
    {
        if (project is null || ClassList.SelectedItem is not LabelCategory category)
        {
            Hint.Text = T("先选中要改名的类别。", "Select the class you want to rename.");
            return;
        }

        var previous = category.Name;
        string name;
        try
        {
            name = project.ValidateCategoryName(ClassName.Text, category.Id);
        }
        catch (InvalidOperationException exception)
        {
            Hint.Text = exception.Message;
            return;
        }

        if (Commit(() => category.Name = name, () => category.Name = previous))
        {
            ClassName.Clear();
        }
    }

    private void OnRemoveClass(object sender, RoutedEventArgs e)
    {
        if (project is null || ClassList.SelectedItem is not LabelCategory category)
        {
            return;
        }

        if (project.Images.Any(item => item.Annotations.Any(annotation => annotation.ClassId == category.Id))
            || poseDraft?.ClassId == category.Id || polygonCategory?.Id == category.Id)
        {
            Hint.Text = T("该类别仍被标注使用。请先修改或删除相关标注。",
                "This class is still in use. Change or delete its annotations first.");
            return;
        }

        var index = project.Categories.IndexOf(category);
        if (Commit(() => project.Categories.RemoveAt(index), () => project.Categories.Insert(index, category)))
        {
            // An earlier edit may refer to the removed category.
            annotationHistory.Clear();
            RefreshHistoryButtons();
        }
    }

    private void OnClassSelected(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!updatingLists && ClassList.SelectedItem is LabelCategory category)
        {
            ClassName.Text = category.Name;
            ClassName.SelectAll();
        }
    }

    private void OnObjectSelected(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (updatingLists || ObjectList.SelectedItem is not ObjectRow row)
        {
            return;
        }

        if (ConfirmDiscardDraft())
        {
            ResetDraft();
            if (hiddenAnnotations.Remove(row.Annotation))
            {
                RefreshLists();
            }
            selected = row.Annotation;
            if (!UnifiedBoxEditing) SetMode(true);
        }

        RefreshSelection();
    }

    private void OnChangeObjectClass(object sender, RoutedEventArgs e)
    {
        if (selected is not { } annotation || ClassList.SelectedItem is not LabelCategory category)
        {
            Hint.Text = T("选中一个标注和要使用的类别。", "Select an annotation and the class to assign.");
            return;
        }

        var previous = annotation.ClassId;
        if (previous == category.Id) return;
        CommitAnnotation(() => annotation.ClassId = category.Id, () => annotation.ClassId = previous);
    }

    private void OnDeleteObject(object sender, RoutedEventArgs e) => DeleteObject();

    private void DeleteObject()
    {
        if (image is not { } currentImage || selected is not { } removed)
        {
            return;
        }

        var index = currentImage.Annotations.IndexOf(removed);
        if (index < 0)
        {
            return;
        }

        CommitAnnotation(
            () =>
            {
                currentImage.Annotations.RemoveAt(index);
                selected = null;
            },
            () =>
            {
                currentImage.Annotations.Insert(index, removed);
                selected = removed;
            });
    }

    private void OnClearObjects(object sender, RoutedEventArgs e)
    {
        if (image is null || image.Annotations.Count == 0
            || !Confirm(T("清空当前图片的全部标注？", "Remove all annotations from this image?"), T("清空标注", "Clear annotations")))
        {
            return;
        }

        SetNegative(false, clearAnnotations: true);
    }

    private void OnMarkNegative(object sender, RoutedEventArgs e)
    {
        if (image is null)
        {
            Negative.IsChecked = false;
            return;
        }

        var mark = Negative.IsChecked == true;
        var clear = mark && image.Annotations.Count > 0;
        if (mark && !ConfirmDiscardDraft())
        {
            Negative.IsChecked = image.IsNegative;
            return;
        }

        if (clear && !Confirm(T("标记为负样本会清除当前图片的全部标注。继续吗？",
            "Marking this image as a negative sample will remove all its annotations. Continue?"), T("标为负样本", "Mark as negative")))
        {
            Negative.IsChecked = image.IsNegative;
            return;
        }

        if (mark)
        {
            ResetDraft();
        }
        SetNegative(mark, clear);
    }

    private void SetNegative(bool mark, bool clearAnnotations)
    {
        if (image is not { } currentImage)
        {
            return;
        }

        var previous = currentImage.IsNegative;
        var annotations = currentImage.Annotations;
        var current = selected;
        if (mark == previous && !clearAnnotations) return;
        CommitAnnotation(
            () =>
            {
                currentImage.IsNegative = mark;
                if (clearAnnotations)
                {
                    currentImage.Annotations = [];
                    selected = null;
                }
            },
            () =>
            {
                currentImage.IsNegative = previous;
                currentImage.Annotations = annotations;
                selected = current;
            });
    }

    private bool Commit(Action change, Action undo)
    {
        if (project is null)
        {
            return false;
        }

        change();
        try
        {
            project.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            undo();
            RefreshLists();
            Hint.Text = T($"保存失败，请检查磁盘空间和写入权限。{exception.Message}",
                $"Save failed. Check disk space and write permissions. {exception.Message}");
            return false;
        }

        RefreshLists();
        Hint.Text = T("已保存。", "Saved. ") + TaskHint();
        ProjectChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void RefreshLists(bool preserveImageSelection = true, bool navigating = false)
    {
        var currentKeypoint = PosePointSelection.SelectedIndex;
        updatingLists = true;
        if (navigating)
        {
            // No project data changed on A/D or a list click. Keep the grouped
            // collection, counts and category selection intact.
            if (!preserveImageSelection) SelectCurrentImage();
            UpdateImageActions();
        }
        else
        {
            var selectedClass = ClassList.SelectedItem as LabelCategory;
            RefreshImageList(preserveImageSelection);
            UpdateProgress();
            ClassList.ItemsSource = project?.Categories.ToList();
            ClassList.SelectedItem = selectedClass is not null && project?.Categories.Contains(selectedClass) == true
                ? selectedClass : project?.Categories.FirstOrDefault();
        }

        if (selected is not null && (image?.Annotations.Contains(selected) != true || hiddenAnnotations.Contains(selected)))
        {
            selected = null;
        }
        var objects = image?.Annotations.Select((item, index) =>
            new ObjectRow(item, $"{index + 1}  {CategoryName(item.ClassId)}", !hiddenAnnotations.Contains(item))).ToList() ?? [];
        ObjectList.ItemsSource = objects;
        ObjectList.SelectedItem = objects.FirstOrDefault(row => ReferenceEquals(row.Annotation, selected));
        Negative.IsEnabled = image is not null;
        Negative.IsChecked = image?.IsNegative == true;
        PosePointSelection.SelectedIndex = Math.Max(0, currentKeypoint);
        updatingLists = false;
        ShowAllAnnotationsButton.IsEnabled = objects.Any(item => !item.Shown);
        RefreshHistoryButtons();
        UpdatePoseControls();
        Surface.InvalidateVisual();
    }

    private void RefreshSelection()
    {
        updatingLists = true;
        ObjectList.SelectedItem = ObjectList.Items.OfType<ObjectRow>()
            .FirstOrDefault(row => ReferenceEquals(row.Annotation, selected));
        updatingLists = false;
        UpdatePoseControls();
        Surface.InvalidateVisual();
    }

    private string CategoryName(int id) => project?.Categories.FirstOrDefault(item => item.Id == id)?.Name ?? T($"类别 {id}", $"Class {id}");

    private string TaskHint()
    {
        if (project is null)
        {
            return string.Empty;
        }

        if (UnifiedBoxEditing)
            return T("空白处拖动画框。点击框或右侧条目选中，拖动框或手柄调整。Shift+拖动可从已有框内新建。A / D 切图或切换复核问题。",
                "Drag empty space to draw. Select a box or its list entry, then drag the box or its handles to edit. Shift+drag draws inside an existing box. A/D switches images or review issues.");

        var instruction = adjusting
            ? project.Task == YoloTask.Obb
                ? T("拖动框移动，拖动角点调整大小，拖动圆形把手旋转。",
                    "Drag the box to move it, a corner to resize it, or the round handle to rotate it.")
                : T("拖动标注或把手调整形状，Delete 删除选中标注。",
                    "Drag an annotation to move it or a handle to reshape it. Press Delete to remove it.")
            : project.Task switch
            {
                YoloTask.Segment => T("逐点单击，点击起点、右键或 Enter 完成，Backspace 撤销上一个点。",
                    "Click each vertex. Click the first point, right-click, or press Enter to finish. Backspace removes the last point."),
                YoloTask.Pose => T("先拖出实例框，再逐点标注。Shift+单击标记遮挡，右键跳过。",
                    "Drag a box around the object, then place each keypoint. Shift+click to mark it occluded. Right-click to skip."),
                YoloTask.Obb => T("拖出矩形，拖动圆形把手旋转，然后直接画下一个框。",
                    "Drag to draw a box. Drag the round handle to rotate it, then draw the next box."),
                _ => string.Empty,
            };
        return instruction + T(" A / D 切图或切换复核问题，W / V 切换工具，滚轮缩放，空格拖动平移。",
            " A/D to switch images or review issues. W/V to switch tools. Scroll to zoom. Hold Space and drag to pan.");
    }

    private void OnDrawMode(object sender, RoutedEventArgs e) => SetMode(false);

    private void OnAdjustMode(object sender, RoutedEventArgs e) => SwitchToAdjust();

    private void SwitchToAdjust()
    {
        if (!ConfirmDiscardDraft())
        {
            AdjustTool.IsChecked = adjusting;
            return;
        }

        ResetDraft();
        SetMode(true);
    }

    private void SetMode(bool edit)
    {
        autoRegionClass = null;
        EndAutoStroke();
        adjusting = edit;
        placingPosePoint = false;
        AdjustTool.IsChecked = edit;
        DrawTool.IsChecked = !edit;
        Surface.Cursor = edit ? Cursors.Arrow : Cursors.Cross;
        Hint.Text = TaskHint();
        UpdatePoseControls();
        Surface.InvalidateVisual();
    }

    private void OnViewportResized(object sender, SizeChangedEventArgs e)
    {
        if (fitImage && bitmap is not null)
        {
            UpdateZoom();
        }
    }

    private void OnFit(object sender, RoutedEventArgs e) => FitImage();

    private void FitImage()
    {
        if (pan is not null) Viewport.ReleaseMouseCapture();
        fitImage = true;
        UpdateZoom();
        Viewport.ScrollToHome();
    }

    private void OnActualSize(object sender, RoutedEventArgs e)
    {
        fitImage = false;
        zoom = 1 / VisualTreeHelper.GetDpi(Surface).DpiScaleX;
        UpdateZoom();
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomBy(1.25);

    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomBy(0.8);

    private void UpdateZoom()
    {
        // With Auto, two existing scrollbars can keep each other visible even
        // when the fitted image would fit the full viewport without them.
        var bars = fitImage ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        Viewport.HorizontalScrollBarVisibility = Viewport.VerticalScrollBarVisibility = bars;
        if (bitmap is null || image is null)
        {
            Surface.Width = Surface.Height = 0;
            ZoomText.Text = string.Empty;
        }
        else
        {
            var dpi = VisualTreeHelper.GetDpi(Surface).DpiScaleX;
            if (fitImage)
            {
                var width = Math.Max(1, Viewport.ActualWidth - 3);
                var height = Math.Max(1, Viewport.ActualHeight - 3);
                zoom = Math.Clamp(Math.Min(width / image.Width, height / image.Height), 0.001, 12);
            }

            Surface.Width = image.Width * zoom;
            Surface.Height = image.Height * zoom;
            ZoomText.Text = $"{zoom * dpi:P0}";
        }

        Surface.InvalidateVisual();
    }
}
