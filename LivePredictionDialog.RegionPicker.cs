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

            var instructions = new TextBlock { Margin = new Thickness(0, 0, 0, 10) };
            instructions.SetResourceReference(StyleProperty, "Hint");
            AutomationProperties.SetLiveSetting(instructions, AutomationLiveSetting.Polite);
            DockPanel.SetDock(instructions, Dock.Top);
            layout.Children.Add(instructions);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var retry = new Button { Content = T("重新获取预览", "Retry preview"), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = T("取消", "Cancel"), IsCancel = true };
            var apply = new Button { Content = T("使用此区域", "Use this region"), IsDefault = true, IsEnabled = false, Margin = new Thickness(6, 0, 0, 0) };
            apply.SetResourceReference(StyleProperty, "PrimaryButton");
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
            Point? start = null;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(160) };
            long deadline = 0;

            void BeginPreview()
            {
                instructions.ClearValue(TextBlock.ForegroundProperty);
                instructions.Text = T($"请在 30 秒内切到「{target.Title}」，让窗口完整显示。停留约一秒后切回 YoloHelper 查看预览。",
                    $"Switch to “{target.Title}” within 30 seconds and keep it fully visible. Wait about a second, then return to YoloHelper for the preview.");
                retry.Visibility = Visibility.Collapsed;
                deadline = Environment.TickCount64 + 30_000;
                timer.Start();
            }

            void StopWaiting(string message)
            {
                timer.Stop();
                instructions.Text = message;
                instructions.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                retry.Visibility = target.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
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
                if (rectangle.Width * snapshot.PixelWidth >= 2 && rectangle.Height * snapshot.PixelHeight >= 2) draft = rectangle;
                DrawSelection(draft);
                apply.IsEnabled = draft.HasValue;
            };
            surface.LostMouseCapture += (_, _) =>
            {
                if (start is null) return;
                start = null;
                DrawSelection(draft);
                apply.IsEnabled = draft.HasValue;
            };

            timer.Tick += (_, _) =>
            {
                if (!target.IsAvailable)
                {
                    StopWaiting(T("目标窗口已关闭。请返回选择其它窗口。", "The target window closed. Go back and choose another window."));
                    return;
                }
                if (Environment.TickCount64 >= deadline)
                {
                    StopWaiting(T("未取得预览。请重试，并让目标窗口保持在前台且完整可见。",
                        "No preview was captured. Retry and keep the target window fully visible in the foreground."));
                    return;
                }
                try
                {
                    if (target.TryCapturePreview() is not { } snapshot) return;
                    timer.Stop();
                    var scale = Math.Min(Math.Max(1, ActualWidth - 40) / snapshot.PixelWidth,
                        Math.Clamp(MaxHeight - 175, 1, 520) / snapshot.PixelHeight);
                    surface.Width = image.Width = snapshot.PixelWidth * scale;
                    surface.Height = image.Height = snapshot.PixelHeight * scale;
                    image.Source = snapshot;
                    surface.Visibility = Visibility.Visible;
                    instructions.Text = T("在预览中拖框，选择只在这个区域内识别。", "Drag a box on the preview to limit recognition to that area.");
                    DrawSelection(draft);
                    apply.IsEnabled = draft.HasValue;
                    Activate();
                }
                catch (Exception failure) when (failure is InvalidOperationException or ExternalException or IOException or NotSupportedException)
                {
                    StopWaiting(failure.Message);
                }
            };
            apply.Click += (_, _) => { Region = draft; DialogResult = true; };
            retry.Click += (_, _) => BeginPreview();
            Loaded += (_, _) => BeginPreview();
            Closed += (_, _) => timer.Stop();
        }
    }
}
