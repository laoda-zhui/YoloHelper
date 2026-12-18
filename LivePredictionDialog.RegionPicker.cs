using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed partial class LivePredictionDialog
{
    private Rect? selectedRegion;
    private LiveWindow? regionTarget;
    private readonly Button chooseRegion = new() { Content = T("选择识别区域", "Select region") };
    private readonly Button resetRegion = new() { Content = T("恢复整窗", "Use full window"), Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextBlock regionStatus = new() { VerticalAlignment = VerticalAlignment.Center };

    private FrameworkElement CreateRegionControls()
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(chooseRegion);
        buttons.Children.Add(resetRegion);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(regionStatus);
        regionStatus.SetResourceReference(StyleProperty, "Hint");
        AutomationProperties.SetLiveSetting(regionStatus, AutomationLiveSetting.Polite);
        chooseRegion.Click += (_, _) =>
        {
            if (windows.SelectedItem is not LiveWindow { IsAvailable: true } target)
            {
                UpdateRegionTarget();
                return;
            }
            var picker = new LiveRegionPicker(target, selectedRegion) { Owner = this };
            if (picker.ShowDialog() == true)
            {
                selectedRegion = picker.Region;
                UpdateRegionTarget();
            }
        };
        resetRegion.Click += (_, _) =>
        {
            selectedRegion = null;
            UpdateRegionTarget();
        };
        windows.SelectionChanged += (_, _) =>
        {
            if (!refreshingWindows) UpdateRegionTarget();
        };
        UpdateRegionTarget();
        return row;
    }

    private void UpdateRegionTarget()
    {
        var current = windows.SelectedItem as LiveWindow;
        if (current is null || regionTarget?.SameWindow(current) != true) selectedRegion = null;
        regionTarget = current;
        chooseRegion.IsEnabled = current?.IsAvailable == true;
        resetRegion.IsEnabled = selectedRegion.HasValue;
        regionStatus.Text = selectedRegion.HasValue ? T("识别范围 · 已选区域", "Scope · Selected region") : T("识别范围 · 整个窗口", "Scope · Full window");
    }

    private sealed class LiveRegionPicker : DialogWindow
    {
        public Rect? Region { get; private set; }

        public LiveRegionPicker(LiveWindow target, Rect? previous)
        {
            Title = T("选择识别区域", "Select recognition region");
            Width = Math.Min(760, SystemParameters.WorkArea.Width);
            SizeToContent = SizeToContent.Height;
            var layout = new DockPanel { Margin = new Thickness(18) };
            Content = layout;

            var instructions = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            instructions.SetResourceReference(StyleProperty, "Hint");
            AutomationProperties.SetLiveSetting(instructions, AutomationLiveSetting.Polite);
            DockPanel.SetDock(instructions, Dock.Top);
            layout.Children.Add(instructions);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var direct = new Button { Content = T("直接预览可见部分", "Preview visible area"), Margin = new Thickness(0, 0, 6, 0) };
            direct.SetResourceReference(StyleProperty, "PrimaryButton");
            var retry = new Button { Content = T("重新获取预览", "Retry preview"), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = T("取消", "Cancel"), IsCancel = true };
            var apply = new Button { Content = T("使用此区域", "Use this region"), IsDefault = true, IsEnabled = false, Margin = new Thickness(6, 0, 0, 0) };
            apply.SetResourceReference(StyleProperty, "PrimaryButton");
            buttons.Children.Add(direct);
            buttons.Children.Add(retry);
            buttons.Children.Add(cancel);
            buttons.Children.Add(apply);
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);

            var surface = new Canvas { ClipToBounds = true, Cursor = Cursors.Cross, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed, Background = Brushes.Transparent };
            var image = new Image { IsHitTestVisible = false, Stretch = Stretch.Fill };
            var selection = new Rectangle { IsHitTestVisible = false, StrokeThickness = 2,
                Fill = new SolidColorBrush(Color.FromArgb(35, 65, 91, 213)), Visibility = Visibility.Collapsed };
            selection.SetResourceReference(Shape.StrokeProperty, "Accent");
            surface.Children.Add(image);
            surface.Children.Add(selection);
            layout.Children.Add(surface);

            var draft = previous;
            LiveCaptureArea preview = default;
            Point? start = null;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(160) };
            long deadline = 0;

            var lifetime = new CancellationTokenSource();
            bool fullPreview = false;

            async Task BeginPreviewAsync()
            {
                instructions.ClearValue(TextBlock.ForegroundProperty);
                timer.Stop();
                instructions.Text = T("正在获取目标窗口预览…", "Capturing the target window…");
                direct.Visibility = Visibility.Collapsed;
                surface.Visibility = Visibility.Collapsed;
                image.Source = null;
                apply.IsEnabled = false;
                retry.Visibility = Visibility.Collapsed;
                var token = lifetime.Token;
                var result = await target.TryWindowPreviewAsync(token);
                if (token.IsCancellationRequested) return;
                fullPreview = result.HasValue;
                if (result is { } captured)
                {
                    preview = captured.Area;
                    ShowPreview(captured.Image);
                    return;
                }
                instructions.Text = T($"无法获取完整画面。请在 30 秒内点击「{target.Title}」，或直接预览当前可见部分。",
                    $"Full preview unavailable. Click “{target.Title}” within 30 seconds, or preview the visible area.");
                direct.Content = T("直接预览可见部分", "Preview visible area");
                direct.SetResourceReference(StyleProperty, "PrimaryButton");
                direct.Visibility = Visibility.Visible;
                deadline = Environment.TickCount64 + 30_000;
                timer.Start();
            }

            void StopWaiting(string message)
            {
                timer.Stop();
                instructions.Text = message;
                instructions.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                if (!target.IsAvailable) apply.IsEnabled = false;
                direct.Visibility = retry.Visibility = target.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
            }

            void DrawSelection(Rect? area)
            {
                selection.Visibility = area.HasValue ? Visibility.Visible : Visibility.Collapsed;
                if (area is not { } rectangle) return;
                Canvas.SetLeft(selection, rectangle.X * surface.Width);
                Canvas.SetTop(selection, rectangle.Y * surface.Height);
                selection.Width = rectangle.Width * surface.Width;
                selection.Height = rectangle.Height * surface.Height;
            }

            Point Relative(Point point) => new(Math.Clamp(point.X / surface.Width, 0, 1), Math.Clamp(point.Y / surface.Height, 0, 1));

            surface.MouseLeftButtonDown += (_, e) =>
            {
                if (!surface.CaptureMouse()) return;
                start = Relative(e.GetPosition(surface));
                apply.IsEnabled = false;
                DrawSelection(new Rect(start.Value, start.Value));
            };
            surface.MouseMove += (_, e) =>
            {
                if (start is { } first) DrawSelection(new Rect(first, Relative(e.GetPosition(surface))));
            };
            surface.MouseLeftButtonUp += (_, e) =>
            {
                if (start is not { } first || image.Source is not BitmapSource snapshot) return;
                var rectangle = new Rect(first, Relative(e.GetPosition(surface)));
                start = null;
                surface.ReleaseMouseCapture();
                if (rectangle.Width * snapshot.PixelWidth >= 2 && rectangle.Height * snapshot.PixelHeight >= 2)
                {
                    draft = preview.ToClientRegion(rectangle);
                    if (preview.ToPreviewRegion(draft) == null)
                        instructions.Text = T("框选处不可见，请在有画面的区域重新拖框。", "The box is hidden. Draw over a visible part of the image.");
                    else PreviewHint();
                }
                RestoreSelection();
            };
            surface.LostMouseCapture += (_, _) =>
            {
                if (start is null) return;
                start = null;
                RestoreSelection();
            };

            void RestoreSelection()
            {
                var shown = preview.ToPreviewRegion(draft);
                DrawSelection(shown);
                apply.IsEnabled = shown.HasValue;
            }

            void PreviewHint()
            {
                instructions.Text = fullPreview
                    ? T("拖框选择识别区域。预览包含被遮挡的内容，实时识别时请露出选区。",
                        "Drag to select an area. The preview includes covered content. Uncover the area for live prediction.")
                    : preview.IsPartial
                    ? T("完整预览不可用。请在可见部分拖框，或移开遮挡后重新获取预览。",
                        "Only visible content is shown. Drag to select an area, or move the window and refresh the preview.")
                    : T("在预览中拖框选择识别区域。", "Drag a box on the preview to select a recognition area.");
            }

            void ShowPreview(BitmapSource snapshot)
            {
                timer.Stop();
                instructions.ClearValue(TextBlock.ForegroundProperty);
                direct.Visibility = fullPreview ? Visibility.Visible : Visibility.Collapsed;
                direct.Content = T("仅预览可见部分", "Visible area only");
                direct.SetResourceReference(StyleProperty, typeof(Button));
                var scale = Math.Min(Math.Max(1, ActualWidth - 40) / snapshot.PixelWidth,
                    Math.Clamp(MaxHeight - 175, 1, 520) / snapshot.PixelHeight);
                surface.Width = image.Width = snapshot.PixelWidth * scale;
                surface.Height = image.Height = snapshot.PixelHeight * scale;
                image.Source = snapshot;
                surface.Visibility = Visibility.Visible;
                PreviewHint();
                RestoreSelection();
                retry.Visibility = Visibility.Visible;
                // Raising the picker also makes the result visible when Windows denies activation.
                if (!IsActive)
                {
                    Topmost = true;
                    Activate();
                    Topmost = false;
                }
            }

            void CapturePreview(bool manual)
            {
                if (!target.IsAvailable)
                {
                    StopWaiting(T("目标窗口已关闭。请返回选择其它窗口。", "The target window closed. Go back and choose another window."));
                    return;
                }
                if (!manual && Environment.TickCount64 >= deadline)
                {
                    StopWaiting(T("未取得预览。请重试，把目标窗口切到前台并露出要识别的部分。",
                        "No preview was captured. Retry with the target in the foreground and the desired area visible."));
                    return;
                }
                try
                {
                    if (!manual && !target.IsForeground) return;
                    if (target.TryCapturePreview(out var visible, visibleOnly: manual) is not { } snapshot)
                    {
                        if (fullPreview)
                        {
                            instructions.Text = T("目标窗口被遮挡，已保留完整预览。移开遮挡后可重试。",
                                "The target is covered. The full preview is still available. Uncover it and try again.");
                            return;
                        }
                        if (manual && !timer.IsEnabled)
                        {
                            deadline = Environment.TickCount64 + 30_000;
                            timer.Start();
                        }
                        instructions.Text = T("暂时看不到目标内容。请还原窗口或移开遮挡，再点击目标窗口或直接预览。",
                            "No content is visible yet. Restore or uncover the target, then click it or preview again.");
                        return;
                    }
                    fullPreview = false;
                    preview = visible;
                    ShowPreview(snapshot);
                }
                catch (Exception failure) when (failure is InvalidOperationException or ExternalException or IOException or NotSupportedException)
                {
                    StopWaiting(failure.Message);
                }
            }
            timer.Tick += (_, _) => CapturePreview(false);
            direct.Click += (_, _) => CapturePreview(true);
            apply.Click += (_, _) => { Region = draft; DialogResult = true; };
            retry.Click += async (_, _) => await BeginPreviewAsync();
            // SizeToContent expands downwards after capture. Keep the action row on this monitor.
            SizeChanged += (_, e) =>
            {
                if (!IsLoaded || !e.HeightChanged) return;
                var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
                var dpi = VisualTreeHelper.GetDpi(this);
                MaxHeight = work.Height / dpi.DpiScaleY;
                Top = Math.Clamp(Top, work.Top / dpi.DpiScaleY,
                    Math.Max(work.Top / dpi.DpiScaleY, work.Bottom / dpi.DpiScaleY - e.NewSize.Height));
            };
            Loaded += async (_, _) => await BeginPreviewAsync();
            Closed += (_, _) =>
            {
                timer.Stop();
                lifetime.Cancel();
                lifetime.Dispose();
            };
        }
    }
}
