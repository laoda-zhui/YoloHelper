using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YoloStudio.Data;

namespace YoloStudio;

internal sealed partial class AugmentationDialog
{
    private const int W = 480, H = 240;
    private readonly Image before = new(), after = new();
    private readonly TextBlock caption = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button next = new();
    private readonly BitmapSource example = new BitmapImage(new Uri("pack://application:,,,/YoloHelper;component/Assets/AugmentationSample.png"));
    private BitmapSource source = null!;
    private int index = -1;
    private int sample;
    private bool queued;
    private string? focusKey;

    private void AddPreview(StackPanel body, AnnotationProject project)
    {
        var pair = new UniformGrid { Columns = 2 };
        body.Children.Add(pair);
        PanelFor(before, T("原图", "Original"), true);
        PanelFor(after, T("增强示例", "Preview"), false);
        var bar = new DockPanel { Margin = new Thickness(0,6,0,8) };
        body.Children.Add(bar);
        var random = new Button { Content = T("随机预览", "Resample") };
        random.Click += (_, _) => { sample = Random.Shared.Next(1, int.MaxValue); ShowPreview(); };
        DockPanel.SetDock(random, Dock.Right);
        bar.Children.Add(random);
        next.Content = T("换项目图", "Project image");
        next.Visibility = project.Images.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        next.Margin = new Thickness(6,0,6,0);
        DockPanel.SetDock(next, Dock.Right);
        bar.Children.Add(next);
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        caption.FontSize = 12;
        bar.Children.Add(caption);
        before.Source = source = example;
        Loaded += (_, _) => ShowPreview();
        next.Click += async (_, _) =>
        {
            next.IsEnabled = false;
            try
            {
                index = index + 1 >= project.Images.Count ? -1 : index + 1;
                if (index < 0) source = example;
                else
                {
                    var image = project.Images[index];
                    var path = project.GetImagePath(image);
                    source = await Task.Run(() =>
                    {
                        using var file = File.OpenRead(path);
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = file;
                        if (image.Width >= image.Height) bmp.DecodePixelWidth = W;
                        else bmp.DecodePixelHeight = W;
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    });
                }
                before.Source = source;
                ShowPreview();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or System.Runtime.InteropServices.COMException)
            {
                caption.Text = T("图片无法读取，请换一张。", "Image unavailable. Try another.");
            }
            finally
            {
                next.Content = index + 1 >= project.Images.Count ? T("示例图", "Sample") : T("换项目图", "Project image");
                next.IsEnabled = true;
            }
        };

        void PanelFor(Image image, string title, bool left)
        {
            var panel = new Grid { Height = Math.Clamp(SystemParameters.WorkArea.Height - 630, 104, 174), Background = Brushes.White };
            panel.Children.Add(image);
            panel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(202,32,40,58)), CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6), Padding = new Thickness(7,3,7,3),
                Child = new TextBlock { Text = title, Foreground = Brushes.White, FontSize = 12 }
            });
            pair.Children.Add(new Border { Child = panel, Padding = new Thickness(4),
                Margin = left ? new Thickness(0,0,6,0) : new Thickness(6,0,0,0), Style = (Style)FindResource("Card") });
        }
    }

    private void ShowPreview(string? key = null)
    {
        if (key is not null) sample = 0;
        focusKey = key;
        if (queued) return;
        queued = true;
        Dispatcher.InvokeAsync(() =>
        {
            queued = false;
            if (!IsLoaded) return;
            RenderPreview();
        }, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void RenderPreview()
    {
        var rng = new Random(sample);
        double Fraction(string key) => controls[key].Value / 100;
        double Signed(string key) => Fraction(key) * (sample == 0 ? 1 : rng.NextDouble() * 2 - 1);
        bool Trigger(string key)
        {
            var draw = rng.NextDouble();
            return Fraction(key) > (focusKey == key ? 0 : draw);
        }
        bool flipX = Trigger("fliplr"), flipY = Trigger("flipud"), mosaic = Trigger("mosaic"), mix = Trigger("mixup");
        bool probability = focusKey is "fliplr" or "flipud" or "mosaic" or "mixup";
        caption.Text = probability && Fraction(focusKey!) > 0
            ? T($"演示触发效果 · 训练触发概率 {controls[focusKey!].Value:0}%", $"Effect shown · training probability {controls[focusKey!].Value:0}%")
            : T("示意效果 · 训练时按范围随机变化", "Illustration · training varies randomly within the ranges");
        if (controls.Values.All(s => s.Value == 0)) { after.Source = source; return; }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Gray, null, new Rect(0,0,W,H));
            double scale = 1 + Signed("scale");
            dc.PushTransform(new TranslateTransform(W * Signed("translate"), H * Signed("translate")));
            dc.PushTransform(new RotateTransform(Signed("degrees") * 100, W/2, H/2));
            dc.PushTransform(new ScaleTransform(flipX ? -scale : scale, flipY ? -scale : scale, W/2, H/2));
            int count = mosaic ? 2 : 1;
            for (int i = 0; i < count * count; i++)
                Draw(source, new Rect(i % count * W/count, i / count * H/count, W/count, H/count));
            dc.Pop(); dc.Pop(); dc.Pop();
            if (mix)
            {
                dc.PushOpacity(0.5);
                Draw(example, new Rect(W * 0.13, 0, W, H));
                dc.Pop();
            }
            void Draw(BitmapSource bitmap, Rect area)
            {
                double ratio = Math.Min(area.Width / bitmap.PixelWidth, area.Height / bitmap.PixelHeight);
                double w = ratio * bitmap.PixelWidth, h = ratio * bitmap.PixelHeight;
                dc.DrawImage(bitmap, new Rect(area.X + (area.Width-w)/2, area.Y + (area.Height-h)/2, w, h));
            }
        }
        var output = new RenderTargetBitmap(W,H,96,96,PixelFormats.Pbgra32);
        output.Render(visual);
        var pixels = new byte[W*H*4];
        output.CopyPixels(pixels,W*4,0);
        AdjustColor(pixels, Signed("hsv_h") * 6, 1 - Signed("hsv_s"), 1 + Signed("hsv_v"));
        after.Source = BitmapSource.Create(W,H,96,96,PixelFormats.Bgra32,null,pixels,W*4);
    }

    private static void AdjustColor(byte[] pixels, double hue, double saturation, double brightness)
    {
        for (int i=0; i<pixels.Length; i+=4)
        {
            double b=pixels[i], g=pixels[i+1], r=pixels[i+2];
            double max=Math.Max(r,Math.Max(g,b)), delta=max-Math.Min(r,Math.Min(g,b));
            double h = delta == 0 ? 0 : max == r ? (g-b)/delta : max == g ? 2+(b-r)/delta : 4+(r-g)/delta;
            h = (h + hue + 6) % 6;
            double v = Math.Min(255,max*brightness);
            double c = max == 0 ? 0 : v * Math.Min(1,delta/max*saturation);
            double x = c*(1-Math.Abs(h%2-1)), m=v-c;
            (r,g,b) = (int)h switch
            {
                0 => (c,x,0d), 1 => (x,c,0d), 2 => (0d,c,x),
                3 => (0d,x,c), 4 => (x,0d,c), _ => (c,0d,x)
            };
            pixels[i]=(byte)Math.Round(b+m);
            pixels[i+1]=(byte)Math.Round(g+m);
            pixels[i+2]=(byte)Math.Round(r+m);
        }
    }
}
