using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using YoloStudio.Data;

namespace YoloStudio.Annotation;

public partial class AnnotationView
{
    private static string PendingImages => T("待标注", "Unlabeled");
    private static string CompletedImages => T("已标注", "Labeled");

    private sealed class ImageRow : INotifyPropertyChanged
    {
        public ImageRow(ProjectImage image)
        {
            Image = image;
            Section = "";
            RefreshStatus();
        }

        public ProjectImage Image { get; }
        public string Name => Image.OriginalName;
        public string Section { get; private set; }
        public bool IsNegative { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool? Error { get; private set; }
        public string? Findings { get; private set; }

        public void SetMarker(List<QualityIssue>? issues)
        {
            Error = issues?.Any(i => i.Blocking);
            Findings = issues == null ? null : T("上次检查", "Last check") + "\n" +
                string.Join("\n", issues.Take(5).Select(i => i.Title)) + (issues.Count > 5 ? "…" : "");
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Error)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Findings)));
        }

        public bool RefreshStatus()
        {
            if (IsNegative != Image.IsNegative)
            {
                IsNegative = Image.IsNegative;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNegative)));
            }
            var section = IsNegative || Image.Annotations.Count > 0 ? CompletedImages : PendingImages;
            if (Section == section) return false;
            Section = section;
            return true;
        }
    }

    private sealed record RemovedImage(int Index, ProjectImage Image);
    private sealed record ImageRemoval(RemovedImage[] Images, LabelCategory[] Categories);

    private readonly Dictionary<AnnotationProject, Stack<ImageRemoval>> imageRemovalHistory = [];

    internal void ForgetImageRemovalHistory(AnnotationProject deleted) => imageRemovalHistory.Remove(deleted);

    internal void ClearImageRemovalHistory() => imageRemovalHistory.Clear();

    private void SelectCurrentImage()
    {
        var rows = (ImageList.ItemsSource as ListCollectionView)?.SourceCollection as List<ImageRow>;
        int index = image is null ? -1 : project?.Images.IndexOf(image) ?? -1;
        if (ImageList.SelectedItems.Count > 1) ImageList.SelectedItems.Clear();
        ImageList.SelectedItem = rows != null && index >= 0 && index < rows.Count ? rows[index] : null;
    }

    private void RefreshImageList(bool preserveSelection)
    {
        IReadOnlyList<ProjectImage> images = project?.Images ?? [];
        var view = ImageList.ItemsSource as ListCollectionView;
        var rows = view?.SourceCollection as List<ImageRow>;
        var selectedImages = preserveSelection
            ? ImageList.SelectedItems.OfType<ImageRow>().Select(row => row.Image).ToHashSet()
            : null;
        bool restoreSelection;
        if (rows is null || !rows.Select(row => row.Image).SequenceEqual(images))
        {
            RefreshReviewImages(images);
            rows = images.Select(item => new ImageRow(item)).ToList();
            var sections = new PropertyGroupDescription(nameof(ImageRow.Section));
            sections.GroupNames.Add(PendingImages);
            sections.GroupNames.Add(CompletedImages);
            view = new ListCollectionView(rows);
            view.GroupDescriptions.Add(sections);
            ImageList.ItemsSource = view;
            if (snapshot.Length > 0) UpdateMarkers();
            restoreSelection = true;
        }
        else
        {
            bool moved = false;
            foreach (var row in rows) moved |= row.RefreshStatus();
            restoreSelection = moved;
            if (moved) view!.Refresh();
        }

        if (restoreSelection || !preserveSelection)
        {
            if (selectedImages is not null)
            {
                ImageList.SelectedItems.Clear();
                foreach (var row in rows.Where(row => selectedImages.Contains(row.Image))) ImageList.SelectedItems.Add(row);
            }
            else SelectCurrentImage();
        }
        UpdateImageActions();
    }

    private void UpdateImageActions()
    {
        int total = project?.Images.Count ?? 0;
        int current = project is not null && image is not null ? project.Images.IndexOf(image) + 1 : 0;
        int selectedCount = ImageList.SelectedItems.Count;
        ImageCount.Text = selectedCount > 1 ? T($"图片 {total} · 已选 {selectedCount}", $"Images {total} · {selectedCount} selected") :
            current > 0 ? T($"图片（{current} / {total}）", $"Images ({current} / {total})") : T($"图片（{total}）", $"Images ({total})");
        RemoveImagesButton.IsEnabled = selectedCount > 0;
        UndoRemoveImagesButton.IsEnabled = project is not null && imageRemovalHistory.GetValueOrDefault(project)?.Count > 0;
    }

    private void OnImageClick(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0 || ImageList.SelectedItems.Count != 1 ||
            e.OriginalSource is not DependencyObject origin || ItemsControl.ContainerFromElement(ImageList, origin) is not ListBoxItem item ||
            item.Content is not ImageRow row || !ReferenceEquals(ImageList.SelectedItem, row)) return;
        ShowImage(row.Image, preserveImageSelection: true);
    }

    private void OnRemoveImage(object sender, RoutedEventArgs e) => RemoveSelectedImages();

    private void RemoveSelectedImages() =>
        RemoveImages(ImageList.SelectedItems.OfType<ImageRow>().Select(row => row.Image).ToHashSet());

    private void RemoveImages(HashSet<ProjectImage> targets)
    {
        if (project is not { } currentProject || targets.Count == 0) return;
        if (image is not null && targets.Contains(image) && (HasUnfinishedWork || autoStrokeClass is not null))
        {
            Hint.Text = T("请先完成或取消当前标注，再移除图片。", "Finish or cancel the current annotation before removing the image.");
            return;
        }
        var removed = currentProject.Images.Select((item, index) => new RemovedImage(index, item))
            .Where(entry => targets.Contains(entry.Image)).ToArray();
        if (removed.Length == 0) return;

        var categoryIds = removed.SelectMany(entry => entry.Image.Annotations).Select(item => item.ClassId).ToHashSet();
        var categories = currentProject.Categories.Where(category => categoryIds.Contains(category.Id)).ToArray();
        if (!Commit(() =>
        {
            foreach (var entry in removed.Reverse()) currentProject.Images.RemoveAt(entry.Index);
        }, () =>
        {
            foreach (var entry in removed) currentProject.Images.Insert(entry.Index, entry.Image);
        })) return;

        if (!imageRemovalHistory.TryGetValue(currentProject, out var history))
            imageRemovalHistory.Add(currentProject, history = new Stack<ImageRemoval>());
        history.Push(new ImageRemoval(removed, categories));
        foreach (var entry in removed) hiddenAnnotations.ExceptWith(entry.Image.Annotations);
        if (image is null || targets.Contains(image))
            LoadImage(ReviewAfterRemoval() ?? (currentProject.Images.Count == 0 ? null : currentProject.Images[Math.Min(removed[0].Index, currentProject.Images.Count - 1)]));
        UpdateImageActions();
        Hint.Text = T($"已从项目移除 {removed.Length} 张图片。点「撤回移除」可恢复。",
            $"Removed {removed.Length} image(s) from the project. Use Undo removal to restore them.");
    }

    private Func<string, ProjectImage?>? RemovedImageForImport()
    {
        if (project is not { } currentProject || !imageRemovalHistory.TryGetValue(currentProject, out var history)) return null;
        var categories = currentProject.Categories.Select(category => category.Id).ToHashSet();
        var removed = history.SelectMany(batch => batch.Images).Select(entry => entry.Image)
            .Where(item => item.Annotations.All(annotation => categories.Contains(annotation.ClassId)))
            .DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        return id => removed.GetValueOrDefault(id);
    }

    private void OnUndoRemoveImages(object sender, RoutedEventArgs e)
    {
        if (project is not { } currentProject || !imageRemovalHistory.TryGetValue(currentProject, out var history)) return;
        var existing = currentProject.Images.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        while (history.TryPeek(out var batch))
        {
            var entries = batch.Images.Where(entry => !existing.Contains(entry.Image.Id)).ToArray();
            if (entries.Length > 0)
            {
                if (!RestoreImages(currentProject, batch, entries)) return;
                history.Pop();
                if (image is null) LoadImage(entries[0].Image);
                UpdateImageActions();
                Hint.Text = T($"已恢复 {entries.Length} 张图片及其标注。", $"Restored {entries.Length} image(s) and their annotations.");
                return;
            }
            history.Pop();
        }
        UpdateImageActions();
        Hint.Text = T("图片已在项目中。", "The images are already in the project.");
    }

    private bool RestoreImages(AnnotationProject currentProject, ImageRemoval batch, RemovedImage[] entries)
    {
        var annotations = entries.SelectMany(entry => entry.Image.Annotations).ToArray();
        var needed = annotations.Select(annotation => annotation.ClassId).ToHashSet();
        var activeIds = currentProject.Categories.Select(category => category.Id).ToHashSet();
        var missing = batch.Categories.Where(category => needed.Contains(category.Id) && !activeIds.Contains(category.Id)).ToArray();
        var replacements = missing.ToDictionary(category => category.Id, category => currentProject.Categories.FirstOrDefault(active =>
            string.Equals(active.Name, category.Name, StringComparison.OrdinalIgnoreCase)));
        var added = missing.Where(category => replacements[category.Id] is null).ToArray();
        var remapped = annotations.Where(annotation => replacements.GetValueOrDefault(annotation.ClassId) is not null)
            .Select(annotation => (Annotation: annotation, Original: annotation.ClassId, Replacement: replacements[annotation.ClassId]!.Id)).ToArray();

        return Commit(() =>
        {
            currentProject.Categories.AddRange(added);
            foreach (var entry in remapped) entry.Annotation.ClassId = entry.Replacement;
            foreach (var entry in entries) currentProject.Images.Insert(Math.Min(entry.Index, currentProject.Images.Count), entry.Image);
        }, () =>
        {
            foreach (var entry in entries) currentProject.Images.Remove(entry.Image);
            foreach (var entry in remapped) entry.Annotation.ClassId = entry.Original;
            foreach (var category in added) currentProject.Categories.Remove(category);
        });
    }
}
