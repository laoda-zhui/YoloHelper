using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YoloStudio.Data;

namespace YoloStudio;

public partial class MainWindow
{
    private void Welcome_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        var panel = new StackPanel { Margin = new Thickness(22) };
        var intro = new DialogWindow { Owner = this, Title = T("开始使用 YoloHelper", "Start using YoloHelper"),
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Width = 540, SizeToContent = SizeToContent.Height };
        panel.Children.Add(new TextBlock { Text = T("用 24 张示例图练习目标检测", "Try detection with 24 sample images"), FontSize = 21, FontWeight = FontWeights.SemiBold });
        foreach (var line in new[] {
            T("01   环境检测通过后即可训练。没有环境时可一键部署或导入离线包。","01   Check your environment before training. Install or import one if needed."),
            T("02   打开示例，查看圆形和方形的标注框。拖动边角可调整，按 D 切换图片。","02   Inspect circle and square labels. Drag corners to adjust, press D for the next image."),
            T("03   到训练页选择 YOLOv8n，确认参数后开始训练。示例仅用于练习流程。","03   Select YOLOv8n in Train and review the parameters. This sample is for practice."),
            T("04   在识别页选择训练记录和图片，点击开始识别。需要保留结果时手动保存。","04   In Predict, choose a trained model and image. Run prediction and save the result if needed.") })
            panel.Children.Add(new TextBlock { Text = line, Style = (Style)FindResource("Hint"), Margin = new Thickness(0,14,0,0) });
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,20,0,0) };
        var skip = new Button { Content = T("稍后再说","Later"), IsCancel = true };
        var sample = new Button { Content = T("创建示例项目","Create sample"), Style = (Style)FindResource("PrimaryButton"),
            IsEnabled = settings.Root.Length > 0, Margin = new Thickness(8,0,0,0) };
        sample.Click += (_, _) => intro.DialogResult = true;
        actions.Children.Add(skip);
        actions.Children.Add(sample);
        panel.Children.Add(actions);
        if (intro.ShowDialog() != true || !ConfirmProjectSwitch()) return;
        try
        {
            var created = CreateSample(settings.Root);
            projects = projects.Append(created).OrderBy(p => p.Name).ToList();
            BindProjects(created);
            RefreshHistory();
            Navigate("label");
            ShowSuccess(T("示例已创建", "Sample created"));
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    internal static AnnotationProject CreateSample(string root)
    {
        var store = new ProjectStore(root);
        var temp = Directory.CreateDirectory(Path.Combine(root, "temp", "sample-" + Guid.NewGuid().ToString("N"))).FullName;
        AnnotationProject? project = null;
        try
        {
            project = store.Create("Shapes " + DateTime.Now.ToString("yyyyMMdd-HHmmss"), YoloTask.Detect);
            var circle = project.AddCategory("circle");
            var square = project.AddCategory("square");
            var rng = new Random(1330);
            for (int i = 0; i < 24; i++)
            {
                var visual = new DrawingVisual();
                var boxes = new List<ImageAnnotation>();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)rng.Next(190,245),225,243)),null,new Rect(0,0,512,384));
                    for (int j = 0; j < 2; j++)
                    {
                        int size = rng.Next(50,155), x = 16 + j * 256 + rng.Next(220-size), y = rng.Next(16,360-size);
                        bool round = (i + j) % 2 == 0;
                        var color = rng.Next(2) == 0 ? Brushes.RoyalBlue : Brushes.Coral;
                        if (round) dc.DrawEllipse(color,null,new Point(x+size/2d,y+size/2d),size/2d,size/2d);
                        else dc.DrawRectangle(color,null,new Rect(x,y,size,size));
                        boxes.Add(new() { ClassId = round ? circle.Id : square.Id, Points = [new(x,y), new(x+size,y+size)] });
                    }
                }
                var image = new RenderTargetBitmap(512,384,96,96,PixelFormats.Pbgra32);
                image.Render(visual);
                var path = Path.Combine(temp, $"shapes-{i:00}.png");
                ProjectImageFile.WritePng(image,path);
                project.ImportFiles([path]).Added.Single().Annotations.AddRange(boxes);
            }
            project.Save();
            return project;
        }
        catch { if (project != null) store.Delete(project); throw; }
        finally { try { Directory.Delete(temp,true); } catch (IOException) { } }
    }
}
