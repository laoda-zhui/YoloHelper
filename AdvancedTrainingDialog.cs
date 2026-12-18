using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using YoloStudio.Services;
using Microsoft.Win32;

namespace YoloStudio;

internal sealed record TrainingConfig(string Size = "n", int Epochs = 10, int ImageSize = 640, int Batch = 4,
    int Patience = 100, string Optimizer = "auto", double LearningRate = .01, int Profile = 0,
    IReadOnlyDictionary<string,double>? Values = null, bool Imported = false, string Family = "YOLOv8")
{
    [JsonIgnore]
    internal AugmentationProfile Augmentation => new(AugmentationDialog.Names[Profile], Values);

    internal static TrainingConfig? Read(string directory)
    {
        try
        {
            var path = Path.Combine(directory,"training.json");
            if (!File.Exists(path)) return null;
            var c = JsonSerializer.Deserialize<TrainingConfig>(File.ReadAllText(path));
            if (c is not { Family: "YOLOv8" or "YOLO11" or "YOLO26", Size: "n" or "s" or "m" or "l" or "x", Epochs: >0, ImageSize: >=32, Batch: >0,
                Patience: >=0, Optimizer: "auto" or "SGD" or "Adam" or "AdamW", LearningRate: >0 and <=1, Profile: >=0 and <=4 }
                || c.ImageSize % 32 != 0) return null;
            string[] keys = ["degrees","translate","scale","fliplr","flipud","hsv_h","hsv_s","hsv_v","mosaic","mixup"];
            if (c.Profile == 0) return c with { Values = null };
            return c.Values?.Count == keys.Length && keys.All(k => c.Values.TryGetValue(k,out var v) && v >= 0 &&
                v <= (k switch { "degrees"=>180, "translate"=>.5, "scale"=>.9, "hsv_h"=>.1, _=>1 })) ? c : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static void Save(string directory, TrainingConfig config)
    {
        var path = Path.Combine(directory,"training.json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(config));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed class AdvancedTrainingDialog : DialogWindow
{
    internal TrainingConfig Result;
    internal string? Initial;
    internal int Power;

    internal AdvancedTrainingDialog(TrainingConfig config, string? initial, int power, IEnumerable<TrainingRun> history, Style help, bool cloud=false)
    {
        Result = config;
        Initial = initial;
        Title = T("高级训练设置", "Advanced training");
        Width = Math.Min(530,SystemParameters.WorkArea.Width);
        SizeToContent = SizeToContent.Height;
        var panel = new StackPanel { Margin = new Thickness(20,10,20,18) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void Label(string text, string description)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,10,0,5) };
            row.Children.Add(new TextBlock { Text=text, FontWeight=FontWeights.SemiBold });
            var button = new Button { Style=help };
            AutomationProperties.SetName(button,text);
            AutomationProperties.SetHelpText(button,description);
            row.Children.Add(button);
            panel.Children.Add(row);
        }
        Label(T("初始权重","Initial weights"),T("使用已有模型结构和权重新建训练，原记录保留。","Start a separate run using the existing architecture and weights."));
        var sources = new ComboBox { SelectedIndex=0, MinWidth=160 };
        sources.Items.Add(T("官方预训练权重","Official pretrained weights"));
        var paths = new List<string?> { null };
        foreach (var run in history)
        {
            paths.Add(run.WeightPath);
            sources.Items.Add(run.DisplayName);
        }
        void SelectPath(string path)
        {
            if (!paths.Contains(path))
            {
                paths.Add(path);
                sources.Items.Add(Path.GetFileName(path));
            }
            sources.SelectedIndex = paths.IndexOf(path);
        }
        if (initial != null) SelectPath(initial);
        var browse = new Button { Content=T("选择 .pt","Browse .pt"), Margin=new Thickness(8,0,0,0) };
        browse.Click += (_,_) =>
        {
            var picker = new OpenFileDialog { Filter="PyTorch (*.pt)|*.pt" };
            if (picker.ShowDialog(this)==true) SelectPath(picker.FileName);
        };
        var files = new DockPanel();
        DockPanel.SetDock(browse,Dock.Right);
        files.Children.Add(browse);
        files.Children.Add(sources);
        panel.Children.Add(files);
        Label(T("优化器","Optimizer"),T("自动模式由 YOLO 选择优化器和学习率。","Auto lets YOLO choose the optimizer and learning rate."));
        var optimizer = new ComboBox { ItemsSource=new[]{"auto","SGD","Adam","AdamW"}, SelectedItem=config.Optimizer };
        panel.Children.Add(optimizer);
        Label(T("初始学习率","Initial learning rate"),T("每步调整权重的幅度，范围大于 0 且不超过 1。","Step size for weight updates. Greater than zero, up to one."));
        var rate = new TextBox { Text=config.LearningRate.ToString(CultureInfo.InvariantCulture), IsEnabled=config.Optimizer!="auto" };
        optimizer.SelectionChanged += (_,_) => rate.IsEnabled=optimizer.SelectedIndex!=0;
        panel.Children.Add(rate);
        Label(T("提前停止 · 等待轮数","Early stopping · patience"),T("验证表现连续多少轮没有改善时停止。0 表示关闭。","Stop after this many epochs without validation improvement. Zero disables it."));
        var patience = new TextBox { Text=config.Patience.ToString() };
        panel.Children.Add(patience);
        Label(T("本次训练完成后","After this run"),T("仅成功完成时提示。电源操作需要再次确认。","Power actions require confirmation after successful training."));
        var finish = new ComboBox { ItemsSource=new[]{T("仅通知","Notify only"),T("提示休眠","Ask to hibernate"),T("提示关机","Ask to shut down")},SelectedIndex=cloud?0:power,IsEnabled=!cloud };
        panel.Children.Add(finish);
        var actions = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,18,0,0) };
        panel.Children.Add(actions);
        actions.Children.Add(new Button { Content=T("取消","Cancel"), IsCancel=true, MinWidth=84 });
        var apply=new Button { Content=T("应用","Apply"), MinWidth=84, IsDefault=true, Margin=new Thickness(8,0,0,0) };
        apply.SetResourceReference(StyleProperty,"PrimaryButton");
        actions.Children.Add(apply);
        apply.Click += (_,_) =>
        {
            if (!int.TryParse(patience.Text,out int n) || n<0 ||
                !double.TryParse(rate.IsEnabled ? rate.Text.Replace(',','.') : "0.01", NumberStyles.Float,CultureInfo.InvariantCulture,out var lr) ||
                !(lr>0 && lr<=1))
            {
                MessageDialog.ShowNotice(this,Title,T("等待轮数须为非负整数，学习率须在 (0, 1]。","Enter nonnegative integer patience and a learning rate in (0, 1]."),true);
                return;
            }
            Result=config with { Optimizer=(string)optimizer.SelectedItem, Patience=n, LearningRate=lr };
            Initial=paths[Math.Max(0,sources.SelectedIndex)];
            Power=finish.SelectedIndex;
            DialogResult=true;
        };
    }
}
