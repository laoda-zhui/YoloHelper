using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YoloStudio.Data;

namespace YoloStudio;

public partial class MainWindow
{
    private enum Lesson { Intro, Select, Next, Train, Check, Epoch, Predict, Image, Finish }
    private Lesson lesson;
    private FrameworkElement? spotlight;
    private (Size View, Rect Hole, Size Card)? tourLayout;

    private void Welcome_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || Tour.Visibility == Visibility.Visible) return;
        Tour.Visibility = Visibility.Visible;
        Tour.LayoutUpdated += PositionTour;
        PreviewKeyDown += TourKey;
        annotation.ObjectList.SelectionChanged += TourSelection;
        annotation.CurrentImageChanged += TourImage;
        TrainNav.Click += TourNavigation;
        PredictNav.Click += TourNavigation;
        QualityButton.Click += TourNavigation;
        PictureButton.Click += TourNavigation;
        Teach(Lesson.Intro);
    }

    private void SkipTour(object sender, RoutedEventArgs e)
    {
        Tour.LayoutUpdated -= PositionTour;
        PreviewKeyDown -= TourKey;
        annotation.ObjectList.SelectionChanged -= TourSelection;
        annotation.CurrentImageChanged -= TourImage;
        TrainNav.Click -= TourNavigation;
        PredictNav.Click -= TourNavigation;
        QualityButton.Click -= TourNavigation;
        PictureButton.Click -= TourNavigation;
        Tour.Visibility = Visibility.Collapsed;
        spotlight = null;
    }

    private void TourKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; SkipTour(sender, e); }
        else if (lesson == Lesson.Next && e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            annotation.NextImageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;
            var targets = new FrameworkElement?[] { spotlight, TourAction, TourSkip }
                .OfType<FrameworkElement>().Where(c => c.IsVisible && c.IsEnabled && c.Focusable).ToList();
            if (targets.Count > 0)
                targets[(targets.FindIndex(c => c.IsKeyboardFocusWithin) + targets.Count +
                    (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1)) % targets.Count].Focus();
        }
    }

    private void TourSelection(object sender, SelectionChangedEventArgs e)
    {
        if (lesson == Lesson.Select && annotation.ObjectList.SelectedIndex >= 0) Teach(Lesson.Next);
    }

    private void TourImage(object? sender, EventArgs e)
    {
        if (lesson == Lesson.Next && annotation.CurrentImage != null) Teach(Lesson.Train);
    }

    // XAML click handlers run first, including the modal dataset check and file picker.
    private void TourNavigation(object sender, RoutedEventArgs e)
    {
        if (lesson == Lesson.Train && sender == TrainNav) Teach(Lesson.Check);
        else if (lesson == Lesson.Check && sender == QualityButton)
        {
            if (TrainPage.Visibility != Visibility.Visible) SkipTour(sender, e);
            else { TrainingParameters.IsExpanded = true; Teach(Lesson.Epoch); }
        }
        else if (lesson == Lesson.Predict && sender == PredictNav) Teach(Lesson.Image);
        else if (lesson == Lesson.Image && sender == PictureButton && picturePath != null) Teach(Lesson.Finish);
    }

    private void TourAction_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            switch (lesson)
            {
                case Lesson.Intro:
                    if (settings.Root.Length == 0) { SkipTour(sender, e); Navigate("deploy"); return; }
                    if (!ConfirmProjectSwitch()) return;
                    var created = CreateSample(settings.Root);
                    projects = projects.Append(created).OrderBy(p => p.Name).ToList();
                    BindProjects(created);
                    RefreshHistory();
                    Navigate("label");
                    Teach(Lesson.Select);
                    break;
                case Lesson.Epoch:
                    if (!int.TryParse(Epochs.Text, out int count) || count < 1)
                    {
                        TourHint.Text = T("请输入正整数，试跑可填 1。", "Enter a positive integer. Try 1 for a short run.");
                        Epochs.Focus();
                        return;
                    }
                    Teach(Lesson.Predict);
                    break;
                case Lesson.Image:
                    var file = project!.GetImagePath(annotation.CurrentImage ?? project.Images.First());
                    PreviewPicture(file);
                    picturePath = file;
                    ResetPreview();
                    RefreshControls();
                    Teach(Lesson.Finish);
                    break;
                case Lesson.Finish:
                    SkipTour(sender, e);
                    if (environment is null) Navigate("deploy");
                    break;
            }
        }
        catch (Exception ex) { SkipTour(sender, e); ShowError(ex.Message); }
    }

    private void Teach(Lesson step)
    {
        lesson = step;
        bool ready = environment is not null;
        (FrameworkElement? target, string title, string hint, string? action) = step switch
        {
            Lesson.Intro => ((FrameworkElement?)null, T("一起试试目标检测", "Try object detection"),
                settings.Root.Length == 0 ? T("先在环境部署页选择可写目录，再从设置打开教程。", "Choose a writable folder in Setup, then reopen the tour from Settings.") :
                T("创建一个独立项目，用 24 张示例图练习标注和训练设置。无需下载，随时按 Esc 退出。", "Create a separate project with 24 sample images. No downloads required. Press Esc to leave at any time."),
                settings.Root.Length == 0 ? T("选择目录", "Choose folder") : T("创建项目并开始", "Create project and start")),
            Lesson.Select => (annotation.ObjectList, T("选中一个标注框", "Select an annotation"),
                T("点击高亮列表中的 circle 或 square 名称，选中图上的标注框。", "Click circle or square in the highlighted list to select its box on the image."), null),
            Lesson.Next => (annotation.NextImageButton, T("换一张图片", "Move to the next image"),
                T("点击「下一张」或按 D。标注修改会自动保存。", "Click Next or press D. Your annotation edits are saved automatically."), null),
            Lesson.Train => (TrainNav, T("进入训练页", "Open model training"),
                T("点击左侧高亮的训练图标，准备检查刚才的标注。", "Click the highlighted training icon on the left to review your dataset."), null),
            Lesson.Check => (QualityButton, T("检查数据集", "Check the dataset"),
                T("点击「数据集检查」，查看有没有漏标或重复图片。关闭报告后继续。", "Click Check dataset to look for missing labels or duplicate images. Close the report to continue."), null),
            Lesson.Epoch => (Epochs, T("设置训练轮数", "Set the epoch count"),
                T("模型看完整套训练图片算一轮。试着输入 1，也可以保留原值。这里只练习设置，不会启动训练。", "One epoch covers the training set once. Try entering 1 or keep the current value. This won’t start training."), T("确认轮数", "Confirm epochs")),
            Lesson.Predict => (PredictNav, T("进入模型识别", "Open prediction"),
                T("训练完成的模型会出现在历史记录里。点击左侧识别图标，试试准备一张图片。", "Trained models appear in history. Click the prediction icon on the left to prepare an image."), null),
            Lesson.Image => (PictureButton, T("选择待识别的图片", "Choose a test image"),
                T("点击「选择图片」打开本地图片，或直接使用刚才看过的示例图。", "Choose a local image or use the sample you just viewed."), T("使用示例图", "Use sample image")),
            _ => (null, T("图片已就绪", "Image ready"),
                ready && !History.HasItems ? T("练习项目已保留。回训练页试跑一轮，或选择已有的本地模型，再点「开始识别」。", "Your project is saved. Train for one epoch or browse for a local model, then select Run prediction.") :
                ready ? T("练习项目已保留。选择一个训练好的模型，再点「开始识别」。", "Your project is saved. Choose a trained model, then select Run prediction.") :
                T("练习项目已保留。可检测或部署本机环境，也可在训练页使用云端训练。", "Your project is saved. Set up your local environment or select cloud training on the Train page."),
                ready ? T("完成教程", "Finish") : T("完成并去部署", "Finish and open setup"))
        };
        spotlight = target;
        TourCount.Text = step == Lesson.Intro ? T("新手教程", "Guided tour") : $"{(int)step:00}   /   {(int)Lesson.Finish:00}";
        TourProgress.Width = 308.0 * (int)step / (int)Lesson.Finish;
        TourTitle.Text = title;
        TourHint.Text = hint;
        TourAction.Content = action;
        TourAction.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        tourLayout = null;
        if (target != null)
            Dispatcher.InvokeAsync(() =>
            {
                if (spotlight == target) target.BringIntoView();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        if (step == Lesson.Epoch) { Epochs.Focus(); Epochs.SelectAll(); }
        else if (action != null) TourAction.Focus();
        else if (step == Lesson.Select || target?.Focus() != true) TourSkip.Focus();
    }

    private void PositionTour(object? sender, EventArgs e)
    {
        var view = Tour.RenderSize;
        var card = TourCard.RenderSize;
        if (view.Width == 0 || card.Height == 0) return;
        var bounds = new Rect(view);
        var hole = Rect.Empty;
        if (spotlight is { ActualWidth: > 0, ActualHeight: > 0 } control)
        {
            hole = new Rect(control.TranslatePoint(new Point(), Tour), control.RenderSize);
            hole.Intersect(bounds);
        }
        if (tourLayout == (view, hole, card)) return;
        tourLayout = (view, hole, card);
        var mask = new RectangleGeometry(bounds);
        double x = (view.Width - card.Width) / 2, y = (view.Height - card.Height) / 2;
        TourRing.Visibility = hole.IsEmpty ? Visibility.Hidden : Visibility.Visible;
        if (hole.IsEmpty) TourShade.Data = mask;
        else
        {
            TourShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, mask, new RectangleGeometry(hole));
            Canvas.SetLeft(TourRing, hole.Left - 4);
            Canvas.SetTop(TourRing, hole.Top - 4);
            TourRing.Width = hole.Width + 8;
            TourRing.Height = hole.Height + 8;
            x = hole.Left + (hole.Width - card.Width) / 2;
            y = hole.Top + (hole.Height - card.Height) / 2;
            if (hole.Right + 32 + card.Width <= view.Width) x = hole.Right + 18;
            else if (hole.Left >= card.Width + 32) x = hole.Left - card.Width - 18;
            else y = hole.Bottom + 32 + card.Height <= view.Height ? hole.Bottom + 18 : hole.Top - card.Height - 18;
        }
        if (lesson == Lesson.Select) y = 14;
        Canvas.SetLeft(TourCard, Math.Clamp(x, 12, Math.Max(12, view.Width - card.Width - 12)));
        Canvas.SetTop(TourCard, Math.Clamp(y, 12, Math.Max(12, view.Height - card.Height - 12)));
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
