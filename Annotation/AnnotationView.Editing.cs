using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YoloStudio.Data;

namespace YoloStudio.Annotation;

public partial class AnnotationView
{
    private sealed record AnnotationEdit(Action Apply, Action Revert);

    private sealed class EditHistory
    {
        public List<AnnotationEdit> Undo { get; } = [];
        public List<AnnotationEdit> Redo { get; } = [];
    }

    private readonly Dictionary<ProjectImage, EditHistory> annotationHistory = [];
    private readonly HashSet<ImageAnnotation> hiddenAnnotations = [];

    private bool CommitAnnotation(Action change, Action reverse)
    {
        if (image is not { } current || !Commit(change, reverse)) return false;

        if (!annotationHistory.TryGetValue(current, out var history))
        {
            history = new EditHistory();
            annotationHistory.Add(current, history);
        }
        history.Undo.Add(new AnnotationEdit(change, reverse));
        if (history.Undo.Count > 40) history.Undo.RemoveAt(0);
        history.Redo.Clear();
        RefreshHistoryButtons();
        return true;
    }

    private void RefreshHistoryButtons()
    {
        var history = image is null ? null : annotationHistory.GetValueOrDefault(image);
        var drafting = polygon.Count > 0 || poseDraft is not null || placingPosePoint || drag is not null;
        UndoAnnotationButton.IsEnabled = polygon.Count > 0 || poseDraft is not null && nextPosePoint > 0 ||
            !drafting && history?.Undo.Count > 0;
        RedoAnnotationButton.IsEnabled = !drafting && history?.Redo.Count > 0;
    }

    private void OnUndoAnnotation(object sender, RoutedEventArgs e) => StepAnnotationHistory(redo: false);

    private void OnRedoAnnotation(object sender, RoutedEventArgs e) => StepAnnotationHistory(redo: true);

    private void StepAnnotationHistory(bool redo)
    {
        if (!redo && UndoDraftPoint()) return;
        if (drag is not null || polygon.Count > 0 || poseDraft is not null || placingPosePoint) return;
        if (image is null || !annotationHistory.TryGetValue(image, out var history)) return;

        var source = redo ? history.Redo : history.Undo;
        var target = redo ? history.Undo : history.Redo;
        if (source.Count == 0) return;
        var edit = source[^1];
        if (!Commit(redo ? edit.Apply : edit.Revert, redo ? edit.Revert : edit.Apply)) return;

        source.RemoveAt(source.Count - 1);
        target.Add(edit);
        RefreshHistoryButtons();
        Hint.Text = redo ? T("已重做并保存。", "Edit redone and saved.") : T("已撤销并保存。", "Edit undone and saved.");
    }

    private bool TryHandleAnnotationHistory(Key key, ModifierKeys modifiers)
    {
        if (modifiers == ModifierKeys.Control && key is Key.Z or Key.Y)
        {
            StepAnnotationHistory(redo: key == Key.Y);
            return true;
        }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z)
        {
            StepAnnotationHistory(redo: true);
            return true;
        }
        return false;
    }

    private bool UndoDraftPoint()
    {
        if (polygon.Count > 0)
        {
            polygon.RemoveAt(polygon.Count - 1);
            if (polygon.Count == 0) polygonCategory = null;
        }
        else if (poseDraft is not null && nextPosePoint > 0)
        {
            poseDraft.Keypoints[--nextPosePoint] = new PosePoint(0, 0, 0);
            UpdatePoseControls();
        }
        else
        {
            return false;
        }
        RefreshHistoryButtons();
        Surface.InvalidateVisual();
        return true;
    }

    private void OnObjectVisibility(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: ObjectRow row } checkbox)
        {
            SetObjectVisibility(row.Annotation, checkbox.IsChecked == true);
        }
    }

    private void SetObjectVisibility(ImageAnnotation annotation, bool visible)
    {
        if (image?.Annotations.Contains(annotation) != true) return;
        if (visible) hiddenAnnotations.Remove(annotation);
        else hiddenAnnotations.Add(annotation);
        if (!visible && ReferenceEquals(selected, annotation))
        {
            selected = null;
            placingPosePoint = false;
        }
        RefreshLists();
    }

    private void OnShowAllAnnotations(object sender, RoutedEventArgs e)
    {
        if (image is null) return;
        hiddenAnnotations.ExceptWith(image.Annotations);
        RefreshLists();
    }
}
