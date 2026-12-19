using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using YoloStudio.Data;
using static YoloStudio.Annotation.AnnotationGeometry;

namespace YoloStudio.Annotation;

public partial class AnnotationView
{
    private enum DragKind { Draw, Move, Vertex, Keypoint, Rotate }

    private sealed record Drag(DragKind Kind, Point Origin, Point PointerOrigin, ImageAnnotation Shape, int Index);

    private readonly List<LabelPoint> polygon = [];
    private LabelCategory? polygonCategory;
    private Point cursor;
    private Drag? drag;
    private ImageAnnotation? dragPreview;
    private ImageAnnotation? poseDraft;
    private int nextPosePoint;
    private bool placingPosePoint;

    private void ResetDraft()
    {
        autoRegionClass = null;
        EndAutoStroke();
        polygon.Clear();
        polygonCategory = null;
        drag = null;
        dragPreview = null;
        poseDraft = null;
        nextPosePoint = 0;
        placingPosePoint = false;
        if (Surface.IsMouseCaptured)
        {
            Surface.ReleaseMouseCapture();
        }

        UpdatePoseControls();
        Surface.InvalidateVisual();
    }

    private Point GetImagePosition(MouseEventArgs e, bool clamp = true)
    {
        var position = e.GetPosition(Surface);
        var point = new Point(position.X / zoom, position.Y / zoom);
        return clamp && image is not null
            ? new Point(Math.Clamp(point.X, 0, image.Width), Math.Clamp(point.Y, 0, image.Height)) : point;
    }

    private void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (image is null || project is null || bitmap is null)
        {
            return;
        }

        Surface.Focus();
        cursor = GetImagePosition(e);
        e.Handled = true;
        if (autoStrokeClass is not null)
        {
            if (autoCandidates.Count > 0)
                Hint.Text = T("请先应用或丢弃现有候选，再画下一笔。", "Apply or discard the current suggestions before drawing another stroke.");
            else if (Surface.CaptureMouse())
                AddAutoStrokePoint(cursor);
            return;
        }
        if (autoRegionClass is not null)
        {
            StartDrag(DragKind.Draw, new ImageAnnotation { Points = Rectangle(cursor, cursor, oriented: false) });
            return;
        }
        if (poseDraft is not null)
        {
            PlaceDraftPosePoint(cursor, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 2);
            return;
        }

        if (placingPosePoint && selected is { } chosen)
        {
            SetSelectedPosePoint(chosen, cursor, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 2);
            return;
        }

        bool drawOverBox = UnifiedBoxEditing && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if ((adjusting || UnifiedBoxEditing && !drawOverBox) && (TryStartEdit() || adjusting))
        {
            return;
        }

        if (project.Task == YoloTask.Obb && selected is { Points.Count: 4 } active
            && !hiddenAnnotations.Contains(active)
            && ((RotationHandle(active) - cursor).Length * zoom <= 8
                || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && Contains(active.Points, cursor, 0)))
        {
            StartDrag(DragKind.Rotate, active);
            return;
        }

        if (ClassList.SelectedItem is not LabelCategory category)
        {
            Hint.Text = T("先在右侧添加并选中一个类别。", "Add and select a class in the right panel first.");
            return;
        }

        if (project.Task == YoloTask.Segment)
        {
            if (polygon.Count >= 3 && ((ToPoint(polygon[0]) - cursor).Length * zoom <= 8 || e.ClickCount == 2))
            {
                CompletePolygon();
                return;
            }

            if (polygon.Count == 0 || (ToPoint(polygon[^1]) - cursor).Length >= 1)
            {
                polygonCategory ??= category;
                polygon.Add(ToLabel(cursor));
                RefreshHistoryButtons();
                Surface.InvalidateVisual();
            }
            return;
        }

        StartDrag(DragKind.Draw, new ImageAnnotation
        {
            ClassId = category.Id,
            Points = Rectangle(cursor, cursor, project.Task == YoloTask.Obb),
        });
    }

    private bool TryStartEdit()
    {
        if (image is null || project is null)
        {
            return false;
        }

        var tolerance = 8 / zoom;
        if (selected is { } active && !hiddenAnnotations.Contains(active))
        {
            if (project.Task == YoloTask.Obb && (RotationHandle(active) - cursor).Length <= tolerance)
            {
                StartDrag(DragKind.Rotate, active);
                return true;
            }

            for (var index = 0; index < active.Keypoints.Count; index++)
            {
                var point = active.Keypoints[index];
                if (point.Visibility > 0 && (new Point(point.X, point.Y) - cursor).Length <= tolerance)
                {
                    PosePointSelection.SelectedIndex = index;
                    StartDrag(DragKind.Keypoint, active, index);
                    return true;
                }
            }

            var handles = Handles(active);
            var hitIndex = -1;
            var nearest = tolerance;
            for (var index = 0; index < handles.Count; index++)
            {
                var distance = (ToPoint(handles[index]) - cursor).Length;
                if (distance <= nearest)
                {
                    nearest = distance;
                    hitIndex = index;
                }
            }
            if (hitIndex >= 0)
            {
                StartDrag(DragKind.Vertex, active, hitIndex);
                return true;
            }
        }

        selected = image.Annotations.LastOrDefault(annotation => !hiddenAnnotations.Contains(annotation) && Contains(annotation.Points, cursor, 4 / zoom));
        RefreshSelection();
        if (selected is not null)
        {
            var rotate = project.Task == YoloTask.Obb && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
            StartDrag(rotate ? DragKind.Rotate : DragKind.Move, selected);
            return true;
        }
        return false;
    }

    private void StartDrag(DragKind kind, ImageAnnotation annotation, int index = -1)
    {
        drag = new Drag(kind, cursor, Mouse.GetPosition(this), annotation, index);
        dragPreview = kind == DragKind.Draw ? null : annotation;
        Surface.CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        cursor = GetImagePosition(e);
        if (autoStrokePoints.Count > 0)
        {
            AddAutoStrokePoint(cursor);
        }
        else if (drag is { } gesture)
        {
            UpdateDragPreview(gesture, cursor);
        }
        else if (polygon.Count > 0)
        {
            Surface.InvalidateVisual();
        }
    }

    private void UpdateDragPreview(Drag gesture, Point at)
    {
        if (project is null || image is null)
        {
            return;
        }

        var source = gesture.Shape;
        var candidate = new ImageAnnotation
        {
            ClassId = source.ClassId,
            Points = source.Points.ToList(),
            Keypoints = source.Keypoints.ToList(),
        };
        var bounds = Bounds(source.Points);
        switch (gesture.Kind)
        {
            case DragKind.Draw:
                candidate.Points = Rectangle(gesture.Origin, at, project.Task == YoloTask.Obb);
                break;
            case DragKind.Move:
                var offset = at - gesture.Origin;
                var deltaX = Math.Clamp(offset.X, -bounds.Left, image.Width - bounds.Right);
                var deltaY = Math.Clamp(offset.Y, -bounds.Top, image.Height - bounds.Bottom);
                candidate.Points = source.Points.Select(point => new LabelPoint(point.X + deltaX, point.Y + deltaY)).ToList();
                candidate.Keypoints = source.Keypoints.Select(point => point.Visibility == 0
                    ? point : new PosePoint(point.X + deltaX, point.Y + deltaY, point.Visibility)).ToList();
                break;
            case DragKind.Vertex when project.Task == YoloTask.Obb:
                candidate.Points = MoveOrientedCorner(source.Points, gesture.Index, at);
                break;
            case DragKind.Vertex when project.Task == YoloTask.Segment:
                candidate.Points[gesture.Index] = ToLabel(at);
                break;
            case DragKind.Vertex:
                if (UnifiedBoxEditing)
                {
                    var destination = ToPoint(Handles(source)[gesture.Index]) + (at - gesture.Origin);
                    at = new Point(Math.Clamp(destination.X, 0, image.Width), Math.Clamp(destination.Y, 0, image.Height));
                }
                candidate.Points = ResizeRectangle(bounds, gesture.Index, at);
                break;
            case DragKind.Keypoint:
                var point = source.Keypoints[gesture.Index];
                candidate.Keypoints[gesture.Index] = new PosePoint(Math.Clamp(at.X, bounds.Left, bounds.Right),
                    Math.Clamp(at.Y, bounds.Top, bounds.Bottom), point.Visibility);
                break;
            case DragKind.Rotate:
                var center = Center(source.Points);
                var initial = gesture.Origin - center;
                var current = at - center;
                if (initial.Length > 0 && current.Length > 0)
                {
                    candidate.Points = Rotate(source.Points, Vector.AngleBetween(initial, current));
                }
                break;
        }

        if (gesture.Kind is DragKind.Draw or DragKind.Move || IsValidShape(candidate))
        {
            dragPreview = candidate;
        }

        Surface.InvalidateVisual();
    }

    private void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (autoStrokeClass is { } strokeLabel && autoStrokePoints.Count > 0)
        {
            AddAutoStrokePoint(GetImagePosition(e), finish: true);
            int count = Math.Min(32, autoStrokePoints.Count);
            var points = new Point[count];
            for (int index = 0; index < count; index++)
                points[index] = autoStrokePoints[count == 1 ? 0 : index * (autoStrokePoints.Count - 1) / (count - 1)];
            autoStrokePoints.Clear();
            Surface.ReleaseMouseCapture();
            Surface.InvalidateVisual();
            e.Handled = true;
            AutoStrokeSelected?.Invoke(strokeLabel, points);
            return;
        }
        if (drag is not { } gesture || project is null)
        {
            return;
        }

        var end = GetImagePosition(e);
        UpdateDragPreview(gesture, end);
        var preview = dragPreview;
        drag = null;
        dragPreview = null;
        Surface.ReleaseMouseCapture();
        e.Handled = true;
        if (autoRegionClass is { } regionLabel)
        {
            if (preview is not null && Bounds(preview.Points) is { Width: >= 2, Height: >= 2 } region)
            {
                autoRegionClass = null;
                Surface.InvalidateVisual();
                AutoRegionSelected?.Invoke(regionLabel, region);
            }
            else Surface.InvalidateVisual();
            return;
        }
        if (preview is null || ReferenceEquals(preview, gesture.Shape) || !IsValidShape(preview))
        {
            Surface.InvalidateVisual();
            return;
        }
        var pointerDelta = e.GetPosition(this) - gesture.PointerOrigin;
        if (UnifiedBoxEditing && Math.Abs(pointerDelta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pointerDelta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            Surface.InvalidateVisual();
            return;
        }

        if (gesture.Kind != DragKind.Draw)
        {
            if (!preview.Points.SequenceEqual(gesture.Shape.Points) || !preview.Keypoints.SequenceEqual(gesture.Shape.Keypoints))
            {
                var previousPoints = gesture.Shape.Points;
                var previousKeypoints = gesture.Shape.Keypoints;
                CommitAnnotation(() =>
                {
                    gesture.Shape.Points = preview.Points;
                    gesture.Shape.Keypoints = preview.Keypoints;
                }, () =>
                {
                    gesture.Shape.Points = previousPoints;
                    gesture.Shape.Keypoints = previousKeypoints;
                });
            }
        }
        else if (project.Task == YoloTask.Pose)
        {
            preview.Keypoints = Enumerable.Repeat(new PosePoint(0, 0, 0), project.KeypointNames.Count).ToList();
            poseDraft = preview;
            nextPosePoint = 0;
            UpdatePoseControls();
        }
        else
        {
            AppendAnnotation(preview);
        }

        Surface.InvalidateVisual();
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (autoStrokePoints.Count > 0)
        {
            autoStrokePoints.Clear();
            Surface.InvalidateVisual();
        }
        if (drag is not null)
        {
            drag = null;
            dragPreview = null;
            Surface.InvalidateVisual();
        }
    }

    private void OnRightDown(object sender, MouseButtonEventArgs e)
    {
        if (poseDraft is not null)
        {
            PlaceDraftPosePoint(default, 0);
            e.Handled = true;
        }
        else if (polygon.Count > 0)
        {
            CompletePolygon();
            e.Handled = true;
        }
    }

    private bool IsValidShape(ImageAnnotation annotation)
    {
        if (image is null || project is null || annotation.Points.Count < 2)
        {
            return false;
        }

        const double tolerance = 1e-7;
        if (annotation.Points.Any(point => point.X < -tolerance || point.Y < -tolerance
            || point.X > image.Width + tolerance || point.Y > image.Height + tolerance))
        {
            return false;
        }

        if (project.Task == YoloTask.Segment)
        {
            return IsValidPolygon(annotation.Points);
        }

        var bounds = Bounds(annotation.Points);
        return bounds.Width >= 1 && bounds.Height >= 1
            && annotation.Keypoints.All(point => point.Visibility == 0 || bounds.Contains(new Point(point.X, point.Y)));
    }

    private bool AppendAnnotation(ImageAnnotation annotation)
    {
        if (image is null)
        {
            return false;
        }

        var previous = selected;
        var wasNegative = image.IsNegative;
        return CommitAnnotation(
            () =>
            {
                image.Annotations.Add(annotation);
                image.IsNegative = false;
                selected = annotation;
            },
            () =>
            {
                image.Annotations.Remove(annotation);
                image.IsNegative = wasNegative;
                selected = previous;
            });
    }

    private void CompletePolygon()
    {
        if (polygonCategory is null)
        {
            return;
        }

        var annotation = new ImageAnnotation { ClassId = polygonCategory.Id, Points = polygon.ToList() };
        if (!IsValidShape(annotation))
        {
            Hint.Text = T("多边形至少需要三个有效顶点，边不能交叉。Backspace 撤销上一个点，Esc 放弃。",
                "A polygon needs at least three vertices and no crossing edges. Backspace removes the last point. Esc cancels.");
            return;
        }

        if (AppendAnnotation(annotation))
        {
            polygon.Clear();
            polygonCategory = null;
            RefreshHistoryButtons();
            Surface.InvalidateVisual();
        }
    }

    private void OnSkipPosePoint(object sender, RoutedEventArgs e) => PlaceDraftPosePoint(default, 0);

    private void OnFinishPose(object sender, RoutedEventArgs e) => FinishPose();

    private void PlaceDraftPosePoint(Point position, int visibility)
    {
        if (poseDraft is not { } current || nextPosePoint >= current.Keypoints.Count)
        {
            return;
        }

        if (visibility > 0 && !Bounds(current.Points).Contains(position))
        {
            Hint.Text = T("请将关键点放在实例框内，或跳过当前点。", "Place the keypoint inside the box or skip it.");
            return;
        }

        current.Keypoints[nextPosePoint++] = new PosePoint(position.X, position.Y, visibility);
        if (nextPosePoint == current.Keypoints.Count)
        {
            FinishPose();
        }

        UpdatePoseControls();
        Surface.InvalidateVisual();
    }

    private void FinishPose()
    {
        if (poseDraft is not { } current)
        {
            return;
        }

        if (current.Keypoints.All(point => point.Visibility == 0))
        {
            nextPosePoint = 0;
            Hint.Text = T("至少标出一个可见或遮挡的关键点。", "Place at least one visible or occluded keypoint.");
            UpdatePoseControls();
            return;
        }

        if (AppendAnnotation(current))
        {
            poseDraft = null;
            nextPosePoint = 0;
            UpdatePoseControls();
            Surface.InvalidateVisual();
        }
    }

    private void OnPlacePosePoint(object sender, RoutedEventArgs e)
    {
        if (selected is not null && PosePointSelection.SelectedIndex >= 0)
        {
            placingPosePoint = true;
            Surface.Focus();
            Hint.Text = T("单击实例框内的位置，Shift+单击标记遮挡，Esc 取消。",
                "Click inside the box to place the point. Shift+click to mark it occluded. Esc cancels.");
        }
    }

    private void OnClearPosePoint(object sender, RoutedEventArgs e)
    {
        if (selected is not null)
        {
            SetSelectedPosePoint(selected, default, 0);
        }
    }

    private void SetSelectedPosePoint(ImageAnnotation annotation, Point position, int visibility)
    {
        var index = PosePointSelection.SelectedIndex;
        if (index < 0 || index >= annotation.Keypoints.Count)
        {
            return;
        }

        if (visibility > 0 && !Bounds(annotation.Points).Contains(position))
        {
            Hint.Text = T("请在实例框内定位关键点。", "Place the keypoint inside the box.");
            return;
        }

        var previous = annotation.Keypoints[index];
        if (visibility == 0 && previous.Visibility > 0 && annotation.Keypoints.Count(point => point.Visibility > 0) == 1)
        {
            Hint.Text = T("每个实例必须保留至少一个可见或遮挡的关键点。",
                "Each object must have at least one visible or occluded keypoint.");
            return;
        }

        placingPosePoint = false;
        var next = new PosePoint(position.X, position.Y, visibility);
        if (next == previous) return;
        CommitAnnotation(() => annotation.Keypoints[index] = next,
            () => annotation.Keypoints[index] = previous);
    }

    private void UpdatePoseControls()
    {
        var drafting = poseDraft is not null;
        var editing = !drafting && adjusting && selected is not null;
        PoseDraftControls.Visibility = drafting ? Visibility.Visible : Visibility.Collapsed;
        PoseEditControls.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        PoseInstruction.Text = drafting && project is not null
            ? nextPosePoint < project.KeypointNames.Count
                ? T($"第 {nextPosePoint + 1} / {project.KeypointNames.Count} 点 · {project.KeypointNames[nextPosePoint]}",
                    $"Point {nextPosePoint + 1} / {project.KeypointNames.Count} · {project.KeypointNames[nextPosePoint]}")
                : T("检查关键点，然后完成实例。", "Review the keypoints, then finish the object.")
            : editing ? T("拖动已标出的点，或选择一个点来重新定位。", "Drag an existing point or select a point to place it again.")
                : T("在画布上拖出实例框后逐点标注。", "Draw a box around the object, then place each keypoint.");
        RefreshHistoryButtons();
    }

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (drag is not null || polygon.Count > 0 || poseDraft is not null || placingPosePoint ||
            autoRegionClass is not null || autoStrokeClass is not null))
        {
            ResetDraft();
            Hint.Text = TaskHint();
            e.Handled = true;
            return;
        }

        if (ReviewList.IsDropDownOpen || Keyboard.FocusedElement is TextBoxBase)
        {
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (ImageList.IsKeyboardFocusWithin && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            return;
        if (TryHandleAnnotationHistory(e.Key, modifiers))
        {
            e.Handled = true;
            return;
        }

        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
        {
            return;
        }

        int digit = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
            _ => -1
        };
        if (digit >= 0 && digit < ClassList.Items.Count && modifiers == ModifierKeys.None)
        {
            ClassList.SelectedIndex = digit;
            ClassList.ScrollIntoView(ClassList.SelectedItem);
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.C when modifiers == ModifierKeys.None:
                CopyPrevious();
                break;
            case Key.Left:
            case Key.A:
                MoveImage(-1);
                break;
            case Key.Right:
            case Key.D:
                MoveImage(1);
                break;
            case Key.N:
                FindUnlabeled();
                break;
            case Key.W when !UnifiedBoxEditing:
                SetMode(false);
                break;
            case Key.V when !UnifiedBoxEditing:
                SwitchToAdjust();
                break;
            case Key.F when autoStrokePoints.Count == 0:
                FitImage();
                break;
            case Key.Delete when modifiers == ModifierKeys.None:
                // Loading the next image can move focus from the list to the canvas.
                // Never turn a held Delete key into a second removal.
                if (e.IsRepeat) break;
                if (ImageList.IsKeyboardFocusWithin)
                    RemoveSelectedImages();
                else if (selected is not null && (Surface.IsKeyboardFocused || ObjectList.IsKeyboardFocusWithin))
                {
                    if (!HasUnfinishedWork && autoStrokeClass is null) DeleteObject();
                }
                else if (Surface.IsKeyboardFocused && selected is null && image is not null)
                    RemoveImages([image]);
                else
                    return;
                break;
            case Key.Enter when autoStrokeClass is not null && Surface.IsKeyboardFocused && ApplyAutoCandidates.IsEnabled:
                ApplyAutoAnnotations();
                break;
            case Key.Enter when polygon.Count > 0:
                CompletePolygon();
                break;
            case Key.Enter when poseDraft is not null:
                FinishPose();
                break;
            case Key.Back when UndoDraftPoint():
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private static IReadOnlyList<LabelPoint> Handles(ImageAnnotation annotation)
    {
        if (annotation.Points.Count != 2)
        {
            return annotation.Points;
        }

        var rect = Bounds(annotation.Points);
        var middleX = rect.Left + rect.Width / 2;
        var middleY = rect.Top + rect.Height / 2;
        return [ToLabel(rect.TopLeft), new LabelPoint(middleX, rect.Top), ToLabel(rect.TopRight), new LabelPoint(rect.Right, middleY),
            ToLabel(rect.BottomRight), new LabelPoint(middleX, rect.Bottom), ToLabel(rect.BottomLeft), new LabelPoint(rect.Left, middleY)];
    }

    private Point RotationHandle(ImageAnnotation annotation)
    {
        var start = ToPoint(annotation.Points[0]);
        var edge = ToPoint(annotation.Points[1]) - start;
        var midpoint = start + edge / 2;
        var outward = midpoint - Center(annotation.Points);
        outward.Normalize();
        var outside = midpoint + outward * (24 / zoom);
        if (image is null || outside.X < 0 || outside.Y < 0 || outside.X > image.Width || outside.Y > image.Height)
        {
            return midpoint - outward * Math.Min(24 / zoom, edge.Length / 3);
        }

        return outside;
    }

    private Point Scale(LabelPoint point) => new(point.X * zoom, point.Y * zoom);

    private void DrawContent(DrawingContext context)
    {
        if (bitmap is null || image is null)
        {
            return;
        }

        var area = new Rect(0, 0, Surface.Width, Surface.Height);
        context.PushClip(new RectangleGeometry(area));
        context.DrawImage(bitmap, area);
        foreach (var annotation in image.Annotations)
        {
            if (drag?.Shape != annotation && !hiddenAnnotations.Contains(annotation))
            {
                DrawAnnotation(context, annotation, ReferenceEquals(selected, annotation) && (adjusting || UnifiedBoxEditing), false);
            }
        }

        foreach (var candidate in autoCandidates.Where(item => item.Accepted))
        {
            DrawAnnotation(context, candidate.Shape, false, false, candidate.Caption);
        }

        if (dragPreview is not null)
        {
            DrawAnnotation(context, dragPreview, drag?.Kind != DragKind.Draw, false, autoRegionClass);
        }
        if (poseDraft is not null)
        {
            DrawAnnotation(context, poseDraft, false, true);
        }
        if (polygon.Count > 0 && polygonCategory is not null)
        {
            var stroke = new Pen(new SolidColorBrush(CategoryColorConverter.GetColor(polygonCategory.Id)), 2);
            for (var index = 0; index < polygon.Count; index++)
            {
                context.DrawEllipse(stroke.Brush, new Pen(Brushes.Black, 1), Scale(polygon[index]), index == 0 ? 5 : 3, index == 0 ? 5 : 3);
                var end = index + 1 < polygon.Count ? Scale(polygon[index + 1]) : Scale(ToLabel(cursor));
                context.DrawLine(stroke, Scale(polygon[index]), end);
            }
        }
        if (autoStrokePoints.Count > 0) DrawAutoStroke(context);
        context.Pop();
    }

    private void DrawAnnotation(DrawingContext context, ImageAnnotation annotation, bool active, bool drawingPose, string? candidateCaption = null)
    {
        var points = Handles(annotation);
        if (points.Count == 0)
        {
            return;
        }

        var color = candidateCaption is null ? CategoryColorConverter.GetColor(annotation.ClassId) : Colors.Orange;
        var stroke = new Pen(new SolidColorBrush(color), active ? 2.5 : 1.75);
        if (candidateCaption is not null) stroke.DashStyle = DashStyles.Dash;
        var fill = new SolidColorBrush(Color.FromArgb(candidateCaption is null ? (byte)45 : (byte)23, color.R, color.G, color.B));
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(Scale(points[0]), true, true);
            for (var index = 1; index < points.Count; index++)
            {
                figure.LineTo(Scale(points[index]), true, false);
            }
        }
        context.DrawGeometry(fill, stroke, geometry);

        var bounds = Bounds(points);
        DrawCaption(context, candidateCaption ?? CategoryName(annotation.ClassId), new Point(bounds.Left * zoom, Math.Max(0, bounds.Top * zoom - 19)), stroke.Brush);
        if (active)
        {
            foreach (var vertex in points)
            {
                context.DrawEllipse(Brushes.White, stroke, Scale(vertex), 4, 4);
            }

        }

        if (project?.Task == YoloTask.Obb && points.Count == 4 && (active || ReferenceEquals(annotation, selected)))
        {
            var midpoint = new LabelPoint((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2);
            var handle = Scale(ToLabel(RotationHandle(annotation)));
            context.DrawLine(stroke, Scale(midpoint), handle);
            context.DrawEllipse(Brushes.White, stroke, handle, 6, 6);
        }

        for (var index = 0; index < annotation.Keypoints.Count; index++)
        {
            var point = annotation.Keypoints[index];
            if (point.Visibility == 0)
            {
                continue;
            }

            var location = Scale(new LabelPoint(point.X, point.Y));
            context.DrawEllipse(point.Visibility == 2 ? stroke.Brush : Brushes.White,
                new Pen(Brushes.Black, 1), location, 4.5, 4.5);
            if (active || drawingPose)
            {
                DrawCaption(context, $"{index + 1}", location + new Vector(5, -13), stroke.Brush);
            }
        }
    }

    private void DrawCaption(DrawingContext context, string text, Point at, Brush foreground)
    {
        var caption = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"), 11, foreground, VisualTreeHelper.GetDpi(Surface).PixelsPerDip);
        context.DrawRoundedRectangle(Brushes.Black, null, new Rect(at.X, at.Y, caption.Width + 8, caption.Height + 3), 3, 3);
        context.DrawText(caption, at + new Vector(4, 1));
    }
}
