using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace YoloStudio;

internal sealed record AugmentationProfile(string Name, IReadOnlyDictionary<string, double>? Options)
{
    internal static readonly AugmentationProfile Default = new(T("YOLO 默认", "YOLO default"), null);
}

internal sealed partial class AugmentationDialog : DialogWindow
{
    private readonly Dictionary<string, Slider> controls = [];
    private readonly ComboBox profiles = new() { Width = 168 };
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    internal static readonly string[] Names = [AugmentationProfile.Default.Name, T("轻度", "Light"), T("强度较高", "Strong"), T("关闭", "Off"), T("自定义", "Custom")];
    private bool loading, initialized;
    internal AugmentationProfile Result { get; private set; }

    internal AugmentationDialog(AugmentationProfile current, bool customPose, Data.AnnotationProject project, Style helpStyle)
    {
        Title = T("数据增强", "Data augmentation");
        Width = Math.Min(800, SystemParameters.WorkArea.Width);
        SizeToContent = SizeToContent.Height;
        Result = current;
        var root = new DockPanel { Margin = new Thickness(20, 14, 20, 18) };
        Content = root;
        var actions = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var apply = new Button { Content = T("应用", "Apply"), MinWidth = 84, IsDefault = true };
        apply.SetResourceReference(StyleProperty, "PrimaryButton");
        DockPanel.SetDock(apply, Dock.Right);
        actions.Children.Add(apply);
        var cancel = new Button { Content = T("取消", "Cancel"), MinWidth = 84, IsCancel = true, Margin = new Thickness(10,0,8,0) };
        DockPanel.SetDock(cancel, Dock.Right);
        actions.Children.Add(cancel);
        var note = new TextBlock { Text = customPose
            ? T("自定义关键点没有左右映射，已禁用翻转。", "Flips disabled for custom keypoints without a left/right map.")
            : T("仅用于训练，原图、标注和验证集保持不变。", "Training only. Originals, labels and validation images stay unchanged."),
            VerticalAlignment = VerticalAlignment.Center };
        note.SetResourceReference(StyleProperty, "Hint");
        actions.Children.Add(note);
        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        body.Children.Add(top);
        profiles.ItemsSource = Names;
        AutomationProperties.SetName(profiles, T("增强方案", "Augmentation profile"));
        top.Children.Add(profiles);
        hint.Margin = new Thickness(14, 0, 0, 0);
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        top.Children.Add(hint);
        AddPreview(body, project);
        var grid = new UniformGrid { Columns = 2 };
        body.Children.Add(grid);
        var geometry = Group(T("位置与方向", "Geometry"), true);
        var color = Group(T("颜色与图像混合", "Color and mixing"), false);

        Add(geometry, "degrees", T("随机旋转", "Rotation"), 180, 1, T("向左或向右旋转的最大角度。", "Maximum angle in either direction."));
        Add(geometry, "translate", T("平移幅度", "Translation"), 50, 1, T("按图片宽度或高度的比例移动。", "Maximum shift relative to image width or height."));
        Add(geometry, "scale", T("缩放幅度", "Scale"), 90, 1, T("例如 20% 表示缩放至原来的 80% 到 120%。", "20% scales images to 80–120% of their original size."));
        Add(geometry, "fliplr", T("水平翻转概率", "Horizontal flip"), 100, 1, T("含文字或区分左右的目标建议设为 0。", "Use zero for text or direction-sensitive classes."));
        Add(geometry, "flipud", T("垂直翻转概率", "Vertical flip"), 100, 1, T("目标可能上下颠倒时再开启。", "Use only when objects can appear upside down."));
        Add(color, "hsv_h", T("色相变化", "Hue"), 10, 0.1, T("按色环比例改变颜色，依赖颜色分类时建议设为 0。", "Fraction of the hue wheel. Use zero for color-based classes."));
        Add(color, "hsv_s", T("饱和度变化", "Saturation"), 100, 1, T("随机改变色彩鲜艳程度。", "Randomly vary color intensity."));
        Add(color, "hsv_v", T("亮度变化", "Brightness"), 100, 1, T("模拟不同光照条件。", "Simulate varying lighting conditions."));
        Add(color, "mosaic", T("拼图概率 · Mosaic", "Mosaic probability"), 100, 1, T("拼接多张图片，让目标出现在不同背景和尺度中。", "Combine images to vary object sizes and backgrounds."));
        Add(color, "mixup", T("叠图概率 · MixUp", "MixUp probability"), 100, 1, T("混合两张图片及标注，过高可能使小目标难以辨认。", "Blend two images and labels. High rates can obscure small objects."));

        profiles.SelectionChanged += (_, _) => LoadProfile();
        profiles.SelectedIndex = Array.IndexOf(Names, current.Name);
        apply.Click += (_, _) =>
        {
            Result = profiles.SelectedIndex == 0 ? AugmentationProfile.Default :
                new(Names[profiles.SelectedIndex], controls.ToDictionary(x => x.Key,
                    x => Math.Round(x.Value.Value / (x.Key == "degrees" ? 1 : 100), 4)));
            DialogResult = true;
        };

        StackPanel Group(string title, bool left)
        {
            var panel = new StackPanel();
            var card = new Border { Child = panel, Padding = new Thickness(16,14,16,8),
                Margin = left ? new Thickness(0,0,6,0) : new Thickness(6,0,0,0) };
            card.SetResourceReference(StyleProperty, "Card");
            grid.Children.Add(card);
            var heading = new TextBlock { Text = title };
            heading.SetResourceReference(StyleProperty, "PanelTitle");
            panel.Children.Add(heading);
            return panel;
        }

        void Add(StackPanel parent, string key, string label, double max, double step, string description)
        {
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 2) };
            parent.Children.Add(row);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var help = new Button { Style = helpStyle };
            AutomationProperties.SetName(help, label);
            AutomationProperties.SetHelpText(help, description);
            row.Children.Add(help);
            var value = new TextBlock { TextAlignment = TextAlignment.Right, FontWeight = FontWeights.SemiBold };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            row.Children.Add(value);
            var slider = new Slider { Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true,
                SmallChange = step, LargeChange = step * 5, IsMoveToPointEnabled = true,
                IsEnabled = !customPose || !key.StartsWith("flip", StringComparison.Ordinal) };
            slider.SetResourceReference(StyleProperty, "AugmentationSlider");
            AutomationProperties.SetName(slider, label);
            controls.Add(key, slider);
            parent.Children.Add(slider);
            void Update() => value.Text = key == "degrees" ? $"±{slider.Value:0}°" : $"{slider.Value:0.#}%";
            Update();
            slider.ValueChanged += (_, _) =>
            {
                Update();
                if (loading) return;
                profiles.SelectedIndex = 4;
                ShowPreview(key);
            };
        }
    }

    private void LoadProfile()
    {
        hint.Text = profiles.SelectedIndex switch
        {
            0 => T("沿用 YOLO 默认设置，适合首次训练。下方为内置版本参考值。", "Use YOLO defaults for a baseline. Values below reflect the bundled version."),
            1 => T("小幅调整位置和光照，适合文字、屏幕截图和固定机位。", "Small shifts and lighting changes for text, screenshots and fixed cameras."),
            2 => T("适合背景和角度多变的场景。请对比验证集效果。", "For varied scenes and angles. Compare validation metrics with the baseline."),
            3 => T("关闭随机增强，保留训练所需的尺寸调整。", "Disable random augmentation. Training still resizes images."),
            _ => T("拖动滑块微调。拼图和叠图概率在整个训练期间生效。", "Adjust the sliders. Mosaic and MixUp rates apply throughout training.")
        };
        if (profiles.SelectedIndex == 4 && initialized) return;
        loading = true;
        foreach (var (key, slider) in controls)
        {
            var (standard, light, strong) = key switch
            {
                "degrees" => (0d, 0, 12),
                "translate" => (10d, 4, 15),
                "scale" => (50d, 10, 60),
                "fliplr" => (50d, 0, 50),
                "hsv_h" => (1.5, 0, 2),
                "hsv_s" => (70d, 10, 70),
                "hsv_v" => (40d, 15, 50),
                "mosaic" => (100d, 0, 100),
                "mixup" => (0d, 0, 10),
                _ => (0d, 0, 0)
            };
            slider.Value = !slider.IsEnabled ? 0 : profiles.SelectedIndex switch
            {
                0 => standard, 1 => light, 2 => strong, 3 => 0,
                _ => Result.Options![key] * (key == "degrees" ? 1 : 100)
            };
        }
        initialized = true;
        loading = false;
        ShowPreview();
    }
}
