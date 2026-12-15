using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
using YoloStudio.Data;

namespace YoloStudio;

internal partial class ImageScopeDialog : DialogWindow
{
    internal sealed class Entry(ProjectImage item, bool selected, Action<int> changed) : INotifyPropertyChanged
    {
        internal ProjectImage Item => item;
        public string Name => string.IsNullOrEmpty(item.OriginalName) ? item.FileName : item.OriginalName;
        public string Status => item.IsNegative ? T("负样本", "Negative") : item.Annotations.Count == 0 ?
            T("待标注", "Pending") : T($"已标注 · {item.Annotations.Count}", $"Labeled · {item.Annotations.Count}");
        public bool Chosen
        {
            get => selected;
            set
            {
                if (value == selected) return;
                selected = value;
                PropertyChanged?.Invoke(this, new(nameof(Chosen)));
                changed(value ? 1 : -1);
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly Entry[] entries;
    private int count;
    private bool bulk;
    internal ProjectImage[] Selection => entries.Where(e => e.Chosen).Select(e => e.Item).ToArray();

    internal ImageScopeDialog(AnnotationProject project, ProjectImage[] selected, bool pending)
    {
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        var initial = selected.ToHashSet();
        entries = project.Images.Where(i => pending ? !i.IsNegative && i.Annotations.Count == 0 : i.Annotations.Count > 0)
            .Select(i => new Entry(i, initial.Contains(i), delta => { count += delta; if (!bulk) { if (Filter.SelectedIndex == 0) UpdateCount(); else Dispatcher.InvokeAsync(Refresh); } })).ToArray();
        count = entries.Count(e => e.Chosen);
        Title += pending ? T(" · 待标注", " · Pending") : T(" · 已标注", " · Labeled");
        Filter.ItemsSource = new[] { T("全部可选", "All eligible"), T("已勾选", "Checked"), T("未勾选", "Unchecked") };
        Filter.SelectedIndex = 0;
        Filter.SelectionChanged += (_, _) => Refresh();
        Search.TextChanged += (_, _) => Refresh();
        All.Click += (_, _) => SetMany(true);
        Invert.Click += (_, _) => SetMany(null);
        Clear.Click += (_, _) => SetMany(false);
        Apply.Click += (_, _) => DialogResult = true;
        Rows.SelectionChanged += async (_, _) =>
        {
            Preview.Source = null;
            if (Rows.SelectedItem is not Entry row) { Info.Text = T("没有匹配的图片", "No matching images"); return; }
            Info.Text = $"{row.Name}\n{row.Item.Width} × {row.Item.Height}";
            try
            {
                await Task.Delay(80);
                if (Rows.SelectedItem != row || !IsVisible) return;
                var bitmap = await Task.Run(() =>
                {
                    using var stream = File.OpenRead(project.GetImagePath(row.Item));
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.StreamSource = stream;
                    img.DecodePixelWidth = Math.Min(480, row.Item.Width);
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.EndInit();
                    img.Freeze();
                    return img;
                });
                if (Rows.SelectedItem == row) Preview.Source = bitmap;
            }
            catch (Exception) { if (Rows.SelectedItem == row) Info.Text = T("无法预览", "Preview unavailable"); }
        };
        Refresh();
    }

    private Entry? anchor;
    private void SelectRange(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox { DataContext: Entry current } box) return;
        Rows.SelectedItem = current;
        int first = anchor == null ? -1 : Rows.Items.IndexOf(anchor);
        int last = Rows.Items.IndexOf(current);
        if (first >= 0 && last >= 0 && System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift))
        {
            bulk = true;
            for (int i = Math.Min(first, last); i <= Math.Max(first, last); i++)
                ((Entry)Rows.Items[i]).Chosen = box.IsChecked == true;
            bulk = false;
            UpdateCount();
        }
        anchor = current;
    }

    private void Refresh()
    {
        var text = Search.Text.Trim();
        Rows.ItemsSource = entries.Where(e => e.Name.Contains(text, StringComparison.OrdinalIgnoreCase) &&
            (Filter.SelectedIndex == 0 || e.Chosen == (Filter.SelectedIndex == 1))).ToArray();
        Rows.SelectedIndex = Rows.Items.Count > 0 ? 0 : -1;
        UpdateCount();
    }

    private void SetMany(bool? state)
    {
        bulk = true;
        foreach (var row in state == false ? entries : (Entry[])Rows.ItemsSource) row.Chosen = state ?? !row.Chosen;
        bulk = false;
        Refresh();
    }

    private void UpdateCount()
    {
        Summary.Text = T($"已选 {count} / {entries.Length} 张   ·   当前显示 {Rows.Items.Count} 张",
            $"Selected {count} / {entries.Length}   ·   Showing {Rows.Items.Count}");
        Apply.IsEnabled = count > 0;
    }
}
