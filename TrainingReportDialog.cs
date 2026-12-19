using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using YoloStudio.Data;
using YoloStudio.Services;

namespace YoloStudio;

internal sealed class TrainingReportDialog : DialogWindow
{
    private sealed record Metric(string Group, string Label, string Description, IReadOnlyList<TrainingMetricPoint> Points,
        double? Checkpoint, bool IsPercent)
    {
        public string Format(double? value) => value?.ToString(IsPercent ? "0.0%" : "G5", CultureInfo.CurrentCulture) ?? "—";
    }

    private sealed record MetricRow(string Name, string Description, string Latest, string Optimum, string Epoch, string Checkpoint);

    public TrainingReportDialog(TrainingRun run, TrainingMetrics? metrics)
    {
        Title = T("训练报告", "Training report");
        Width = Math.Min(900, SystemParameters.WorkArea.Width);
        Height = Math.Min(720, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(540, Width);
        MinHeight = Math.Min(390, Height);
        ResizeMode = ResizeMode.CanResize;

        var layout = new DockPanel { Margin = new Thickness(20, 14, 20, 14) };
        Content = layout;
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        heading.Children.Add(new TextBlock { Text = run.Project, FontSize = 22, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = run.Project });
        string device = run.Device == "cpu" ? "CPU" : T($"CUDA 显卡 {run.Device}", $"CUDA GPU {run.Device}");
        heading.Children.Add(Hint($"{run.ModelLabel} · {TrainingRun.TaskName(run.Task)} · {device} · {run.FinishedAt.LocalDateTime:g}"));
        if (metrics?.Parameters is { } parameters)
        {
            var details = new List<string>();
            if (parameters.Epochs is { } epochs) details.Add(T($"设置轮数 {epochs}", $"Configured epochs {epochs}"));
            if (parameters.ImageSize is { } size) details.Add(T($"图片尺寸 {size} × {size}", $"Image size {size} × {size}"));
            if (parameters.Batch is { } batch) details.Add(batch == -1
                ? T("批量大小 自动", "Batch size Auto") : T($"批量大小 {batch}", $"Batch size {batch}"));
            if (details.Count > 0) heading.Children.Add(Hint(string.Join(" · ", details)));
        }

        var close = new Button { Content = T("关闭", "Close"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 88, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);

        var checkpoints = (run.BestCheckpointMetrics ?? new Dictionary<string, double>())
            .Where(item => item.Key.StartsWith("metrics/", StringComparison.OrdinalIgnoreCase) && double.IsFinite(item.Value))
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.OrdinalIgnoreCase);
        var scores = new List<Metric>();
        var losses = new List<Metric>();
        var seriesByName = (metrics?.Series ?? []).ToDictionary(series => series.Name, StringComparer.OrdinalIgnoreCase);
        foreach (string name in seriesByName.Keys.Concat(checkpoints.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var points = seriesByName.GetValueOrDefault(name)?.Points ?? [];
            bool score = name.StartsWith("metrics/", StringComparison.OrdinalIgnoreCase);
            var (group, label, description) = Describe(name, run.Task, score);
            double? checkpoint = checkpoints.TryGetValue(name, out var value) ? value : null;
            var isPercent = score && points.All(point => point.Value is >= 0 and <= 1) && checkpoint is null or >= 0 and <= 1;
            (score ? scores : losses).Add(new Metric(group, label, description, points, checkpoint, isPercent));
        }

        var tabs = new TabControl { Padding = new Thickness(0, 8, 0, 0), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0) };
        tabs.ItemContainerStyle = TabStyle();
        tabs.Items.Add(new TabItem { Header = T("评估指标", "Validation metrics"),
            Content = ReportPage(scores, metrics?.LastEpoch, minimize: false, hasCheckpoint: checkpoints.Count > 0) });
        tabs.Items.Add(new TabItem { Header = T("损失曲线", "Loss curves"),
            Content = ReportPage(losses, metrics?.LastEpoch, minimize: true, hasCheckpoint: false) });
        layout.Children.Add(tabs);
    }

    private Style TabStyle()
    {
        var header = new FrameworkElementFactory(typeof(ContentPresenter), "HeaderText");
        header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        header.SetValue(TextElement.ForegroundProperty, FindResource("Muted"));
        header.SetValue(TextElement.FontWeightProperty, FontWeights.SemiBold);
        var surface = new FrameworkElementFactory(typeof(Border), "Surface");
        surface.SetValue(Border.PaddingProperty, new Thickness(12, 6, 12, 6));
        surface.SetValue(Border.MarginProperty, new Thickness(0, 0, 6, 0));
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        surface.AppendChild(header);

        var template = new ControlTemplate(typeof(TabItem)) { VisualTree = surface };
        var hovered = new Trigger { Property = IsMouseOverProperty, Value = true };
        hovered.Setters.Add(new Setter(Border.BackgroundProperty, FindResource("SurfaceBrush"), "Surface"));
        template.Triggers.Add(hovered);
        var focused = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty, FindResource("Accent"), "Surface"));
        template.Triggers.Add(focused);
        var selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, FindResource("AccentSurface"), "Surface"));
        selected.Setters.Add(new Setter(TextElement.ForegroundProperty, FindResource("Accent"), "HeaderText"));
        template.Triggers.Add(selected);
        var style = new Style(typeof(TabItem));
        style.Setters.Add(new Setter(TabItem.TemplateProperty, template));
        return style;
    }

    private static FrameworkElement ReportPage(IReadOnlyList<Metric> metrics, int? lastEpoch, bool minimize, bool hasCheckpoint)
    {
        if (metrics.Count == 0)
        {
            string message = minimize
                ? T("这次训练没有可用的损失记录。曲线需要训练输出目录中的 results.csv。",
                    "This run has no available loss records. Curves require results.csv in the training output folder.")
                : T("这次训练没有可用的评估记录。保留了原训练目录时，请检查其中的 results.csv。",
                    "This run has no available validation records. If you still have the original training folder, check for results.csv there.");
            return Card(Hint(message));
        }

        var sections = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var summary = new StackPanel();
        summary.Children.Add(Heading(minimize ? T("损失汇总", "Loss summary") : T("评估汇总", "Validation summary")));
        if (lastEpoch is not null)
            summary.Children.Add(Hint(minimize
                ? T("同一项损失越低通常越好。各项最低值可能来自不同轮次。", "Lower values are usually better for the same loss. Minima can occur in different epochs.")
                : T("评估指标越高通常越好。各项最高值可能来自不同轮次。", "Higher validation scores are usually better. Maxima can occur in different epochs.")));
        if (hasCheckpoint)
            summary.Children.Add(Hint(T("best.pt 验证列来自训练结束时对所保存权重的验证。", "The best.pt column comes from validation of the saved checkpoint after training.")));
        summary.Children.Add(SummaryTable(metrics, lastEpoch, minimize, hasCheckpoint));
        if (!minimize) sections.Children.Add(Card(summary));

        foreach (var group in metrics.Where(metric => metric.Points.Count > 0).GroupBy(metric => metric.Group))
        {
            var lines = group.ToArray();
            sections.Children.Add(ChartCard(group.Key, lines));
        }
        if (minimize) sections.Children.Add(Card(summary));
        return new ScrollViewer { Content = sections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static DataGrid SummaryTable(IReadOnlyList<Metric> metrics, int? lastEpoch, bool minimize, bool hasCheckpoint)
    {
        var rows = metrics.Select(metric =>
        {
            TrainingMetricPoint? optimum = metric.Points.Count == 0 ? null
                : minimize ? metric.Points.MinBy(point => point.Value) : metric.Points.MaxBy(point => point.Value);
            TrainingMetricPoint? latest = metric.Points.Count > 0 && metric.Points[^1].Epoch == lastEpoch ? metric.Points[^1] : null;
            return new MetricRow($"{metric.Group} · {metric.Label}", metric.Description, metric.Format(latest?.Value),
                metric.Format(optimum?.Value), optimum?.Epoch.ToString(CultureInfo.CurrentCulture) ?? "—", metric.Format(metric.Checkpoint));
        }).ToArray();

        var table = new DataGrid
        {
            ItemsSource = rows, IsReadOnly = true, AutoGenerateColumns = false, CanUserSortColumns = false,
            CanUserResizeRows = false, CanUserReorderColumns = false, BorderThickness = new Thickness(0),
            HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            MinRowHeight = 29,
            SelectionUnit = DataGridSelectionUnit.Cell, Margin = new Thickness(0, 8, 0, 0)
        };
        table.SetResourceReference(DataGrid.BackgroundProperty, "SurfaceBrush");
        table.SetResourceReference(DataGrid.RowBackgroundProperty, "SurfaceBrush");
        table.SetResourceReference(DataGrid.ForegroundProperty, "Ink");
        table.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "Rule");
        table.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "Canvas");
        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(DataGridColumnHeader.ForegroundProperty, Application.Current.FindResource("Ink")));
        headerStyle.Setters.Add(new Setter(DataGridColumnHeader.PaddingProperty, new Thickness(6, 6, 6, 6)));
        headerStyle.Setters.Add(new Setter(DataGridColumnHeader.BackgroundProperty, Application.Current.FindResource("Canvas")));
        headerStyle.Setters.Add(new Setter(DataGridColumnHeader.FontWeightProperty, FontWeights.SemiBold));
        table.ColumnHeaderStyle = headerStyle;
        AutomationProperties.SetName(table, minimize ? T("损失汇总表", "Loss summary table") : T("评估汇总表", "Validation summary table"));

        void AddColumn(string label, string property, double width, double minWidth)
        {
            var text = new Style(typeof(TextBlock));
            text.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            text.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(5, 3, 5, 3)));
            if (property == nameof(MetricRow.Name))
            {
                text.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
                text.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(MetricRow.Description))));
            }
            else text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            table.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(property), ElementStyle = text,
                Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = minWidth });
        }

        AddColumn(T("指标", "Metric"), nameof(MetricRow.Name), 3, 156);
        if (lastEpoch is { } epoch)
        {
            AddColumn(T($"末轮（{epoch}）", $"Final ({epoch})"), nameof(MetricRow.Latest), 1, 108);
            AddColumn(minimize ? T("最低值", "Lowest") : T("最高值", "Highest"), nameof(MetricRow.Optimum), 1, 82);
            AddColumn(T("对应轮次", "At epoch"), nameof(MetricRow.Epoch), 1, 94);
        }
        if (hasCheckpoint) AddColumn(T("best.pt 验证", "best.pt validation"), nameof(MetricRow.Checkpoint), 1.3, 142);
        ReportTableLayout.Attach(table, 788);
        return table;
    }

    internal static IEnumerable<Border> LiveCharts(TrainingMetrics metrics, YoloTask task)
    {
        var series = metrics.Series.Select(item =>
        {
            bool score = item.Name.StartsWith("metrics/", StringComparison.OrdinalIgnoreCase);
            var (group, label, description) = Describe(item.Name, task, score);
            return new Metric(group, label, description, item.Points, null, score);
        });
        foreach (var group in series.GroupBy(m => m.Group).OrderByDescending(g => g.First().IsPercent))
            yield return ChartCard(group.Key, group.ToArray(), 142);
    }

    internal static Border ComparisonChart(string name, YoloTask task, TrainingMetricSeries a, TrainingMetricSeries b)
    {
        bool score = name.StartsWith("metrics/", StringComparison.OrdinalIgnoreCase);
        var (group, label, description) = Describe(name, task, score);
        return ChartCard($"{group} · {label}", [new Metric(group, "A", description, a.Points, null, score),
            new Metric(group, "B", description, b.Points, null, score)]);
    }

    private static Border ChartCard(string title, IReadOnlyList<Metric> metrics, double height = 200)
    {
        var content = new StackPanel();
        content.Children.Add(Heading(title));
        var detail = Hint("");
        content.Children.Add(new EpochChart(title, metrics, detail) { Height = height });
        var legend = new WrapPanel { Margin = new Thickness(2, 2, 0, 5) };
        for (int index = 0; index < metrics.Count; index++)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 15, 4),
                ToolTip = metrics[index].Description };
            label.Children.Add(new Rectangle { Fill = EpochChart.BrushFor(index), Width = 14, Height = 3, Margin = new Thickness(0, 0, 5, 0) });
            label.Children.Add(new TextBlock { Text = metrics[index].Label, FontSize = 12 });
            legend.Children.Add(label);
        }
        content.Children.Add(legend);
        content.Children.Add(detail);
        return Card(content);
    }

    private static Border Card(UIElement child)
    {
        var border = new Border { Child = child, Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 10) };
        border.SetResourceReference(StyleProperty, "Card");
        return border;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };

    private static TextBlock Hint(string text)
    {
        var hint = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 2, 0, 1) };
        hint.SetResourceReference(StyleProperty, "Hint");
        return hint;
    }

    private static (string Group, string Label, string Description) Describe(string name, YoloTask task, bool score)
    {
        var label = name[(name.IndexOf('/') + 1)..];
        if (!score)
        {
            var group = name.StartsWith("train/", StringComparison.OrdinalIgnoreCase) ? T("训练损失", "Training loss") : T("验证损失", "Validation loss");
            var (loss, description) = label.ToLowerInvariant() switch
            {
                "box_loss" => (T("边界框", "Box"), T("衡量预测框与标注框的位置差异。", "Measures how closely predicted boxes match labeled boxes.")),
                "cls_loss" or "loss" => (T("分类", "Classification"), T("衡量类别预测的误差。", "Measures errors in class predictions.")),
                "dfl_loss" => ("DFL", T("分布焦点损失，用于优化边界框的定位。", "Distribution focal loss refines bounding box localization.")),
                "seg_loss" => (T("掩膜", "Mask"), T("衡量预测掩膜与标注掩膜之间的差异。", "Measures differences between predicted and labeled masks.")),
                "pose_loss" => (T("关键点位置", "Keypoint position"), T("衡量预测关键点位置的误差。", "Measures errors in predicted keypoint locations.")),
                "kobj_loss" => (T("关键点可见性", "Keypoint visibility"), T("衡量模型对哪些关键点存在或可见的预测误差。", "Measures errors when predicting which keypoints are present or visible.")),
                _ => (label, name)
            };
            return (group, loss, description);
        }

        var groupStart = label.LastIndexOf('(');
        var suffix = groupStart >= 0 && label.EndsWith(')') ? label[groupStart..].ToUpperInvariant() : "";
        var scoreGroup = suffix switch
        {
            "(B)" when task == YoloTask.Obb => T("旋转框", "Oriented boxes"),
            "(B)" => T("边界框", "Bounding boxes"),
            "(M)" => T("分割掩膜", "Segmentation masks"),
            "(P)" => T("关键点", "Keypoints"),
            _ => T("验证集表现", "Validation performance")
        };
        if (suffix is "(B)" or "(M)" or "(P)") label = label[..groupStart];
        return label.ToLowerInvariant() switch
        {
            "precision" => (scoreGroup, T("精确率", "Precision"), T("判为目标的结果中，有多少预测正确。", "Share of predicted detections that are correct.")),
            "recall" => (scoreGroup, T("召回率", "Recall"), T("标注的目标中，有多少被检出。", "Share of labeled objects that were detected.")),
            "map50" => (scoreGroup, "mAP50", T("匹配阈值设为 0.50 时，各类别平均精度的均值。", "Mean average precision across classes at a matching threshold of 0.50.")),
            "map50-95" => (scoreGroup, "mAP50–95", T("匹配阈值从 0.50 到 0.95 时的 mAP 均值。", "Mean AP measured across matching thresholds from 0.50 to 0.95.")),
            "accuracy_top1" => (scoreGroup, T("Top-1 准确率", "Top-1 accuracy"), T("最高分的预测类别与真实类别一致的比例。", "Share of examples with the correct class ranked first.")),
            "accuracy_top5" => (scoreGroup, T("Top-5 准确率", "Top-5 accuracy"), T("前五个预测类别包含真实类别的比例。", "Share of examples with the correct class ranked among the top five.")),
            _ => (scoreGroup, label, name)
        };
    }

    private sealed class EpochChart : FrameworkElement
    {
        private static readonly SolidColorBrush[] Colors = new[] { "#415BD5", "#087B63", "#A0451E", "#853FA4", "#1877A6", "#AA315B", "#66592A", "#4F657F" }
            .Select(color => new SolidColorBrush((Color)ColorConverter.ConvertFromString(color))).ToArray();
        private readonly IReadOnlyList<Metric> metrics;
        private readonly TextBlock detail;
        private readonly int[] epochs;
        private readonly double low;
        private readonly double high;
        private readonly bool showPercent;
        private int? selected;

        public EpochChart(string title, IReadOnlyList<Metric> metrics, TextBlock detail)
        {
            this.metrics = metrics;
            this.detail = detail;
            var points = metrics.SelectMany(metric => metric.Points);
            epochs = points.Select(point => point.Epoch).Distinct().Order().ToArray();
            showPercent = metrics.All(metric => metric.IsPercent);
            low = showPercent ? 0 : Math.Min(0, points.Min(point => point.Value));
            high = showPercent ? 1 : Math.Max(0, points.Max(point => point.Value));
            if (high == low) high = low + 1;
            Height = 200;
            Focusable = true;
            AutomationProperties.SetName(this, T($"{title}。使用左右方向键查看各轮。", $"{title}. Use the left and right arrow keys to inspect epochs."));
            ShowEpoch(null);
        }

        public static Brush BrushFor(int index) => Colors[index % Colors.Length];

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

        private Rect Plot => new(60, 9, Math.Max(1, ActualWidth - 83), Math.Max(1, ActualHeight - 48));

        protected override void OnRender(DrawingContext context)
        {
            base.OnRender(context);
            context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var plot = Plot;
            if (plot.Width <= 1) return;
            var rule = (Brush)FindResource("Rule");
            var muted = (Brush)FindResource("Muted");
            var gridLine = new Pen(rule, 1);
            var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            FormattedText AxisLabel(string label) => new(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI, Microsoft YaHei UI"), 11, muted, pixelsPerDip);

            double X(double epoch) => epochs.Length == 1 ? plot.Left + plot.Width / 2
                : plot.Left + (epoch - epochs[0]) / (epochs[^1] - (double)epochs[0]) * plot.Width;
            double scale = Math.Max(Math.Abs(low), Math.Abs(high));
            double Y(double value) => plot.Bottom - (value / scale - low / scale) / (high / scale - low / scale) * plot.Height;

            for (int tick = 0; tick <= 4; tick++)
            {
                double factor = tick / 4d;
                double value = low * (1 - factor) + high * factor;
                double y = plot.Bottom - factor * plot.Height;
                context.DrawLine(gridLine, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = AxisLabel(value.ToString(showPercent ? "0%" : "G3", CultureInfo.CurrentCulture));
                context.DrawText(label, new Point(Math.Max(0, plot.Left - label.Width - 7), y - label.Height / 2));
            }

            int tickCount = Math.Min(5, epochs.Length);
            for (int tick = 0; tick < tickCount; tick++)
            {
                int epoch = epochs[tickCount == 1 ? 0 : (int)Math.Round(tick * (epochs.Length - 1d) / (tickCount - 1))];
                var label = AxisLabel(epoch.ToString(CultureInfo.CurrentCulture));
                var x = Math.Clamp(X(epoch) - label.Width / 2, 0, Math.Max(0, ActualWidth - label.Width));
                context.DrawText(label, new Point(x, plot.Bottom + 5));
            }
            var epochLabel = AxisLabel(T("轮次", "Epoch"));
            context.DrawText(epochLabel, new Point(plot.Left + (plot.Width - epochLabel.Width) / 2, plot.Bottom + 22));
            if (selected is { } active)
                context.DrawLine(new Pen(muted, 1) { DashStyle = DashStyles.Dot }, new Point(X(active), plot.Top), new Point(X(active), plot.Bottom));
            if (IsKeyboardFocused) context.DrawRectangle(null, new Pen((Brush)FindResource("Accent"), 1), plot);

            for (int index = 0; index < metrics.Count; index++)
            {
                var metric = metrics[index];
                var color = BrushFor(index);
                var pen = new Pen(color, 1.75);
                var geometry = new StreamGeometry();
                using (var figure = geometry.Open())
                {
                    for (int i = 0; i < metric.Points.Count; i++)
                    {
                        var point = metric.Points[i];
                        var position = new Point(X(point.Epoch), Y(point.Value));
                        bool hasPrevious = i > 0 && point.Epoch - metric.Points[i - 1].Epoch == 1;
                        if (hasPrevious) figure.LineTo(position, true, false);
                        else figure.BeginFigure(position, false, false);
                    }
                }
                context.DrawGeometry(null, pen, geometry);
                foreach (var point in metric.Points.Where((point, i) => point.Epoch == selected || metric.Points.Count < 16 ||
                             (i == 0 || point.Epoch - metric.Points[i - 1].Epoch > 1) &&
                             (i == metric.Points.Count - 1 || metric.Points[i + 1].Epoch - point.Epoch > 1)))
                {
                    double radius = point.Epoch == selected ? 4 : 2.2;
                    context.DrawEllipse(color, null, new Point(X(point.Epoch), Y(point.Value)), radius, radius);
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var plot = Plot;
            var point = e.GetPosition(this);
            if (!plot.Contains(point)) return;
            double position = epochs[0] + (point.X - plot.Left) / plot.Width * (epochs[^1] - (double)epochs[0]);
            ShowEpoch(epochs.MinBy(epoch => Math.Abs(epoch - position)));
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!IsKeyboardFocused) ShowEpoch(null);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (Plot.Contains(e.GetPosition(this))) Focus();
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            if (selected is null) ShowEpoch(epochs[^1]);
            InvalidateVisual();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            ShowEpoch(null);
            InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int index = Array.BinarySearch(epochs, selected ?? epochs[^1]);
            switch (e.Key)
            {
                case Key.Left: index = Math.Max(0, index - 1); break;
                case Key.Right: index = Math.Min(epochs.Length - 1, index + 1); break;
                case Key.Home: index = 0; break;
                case Key.End: index = epochs.Length - 1; break;
                default: return;
            }
            ShowEpoch(epochs[index]);
            e.Handled = true;
        }

        private void ShowEpoch(int? epoch)
        {
            if (selected == epoch && detail.Text.Length > 0) return;
            selected = epoch;
            detail.Text = epoch is { } active ? T($"第 {active} 轮", $"Epoch {active}") + " · " + string.Join(" · ",
                metrics.Select(metric => $"{metric.Label} {metric.Format(metric.Points.Where(point => point.Epoch == active).Select(point => (double?)point.Value).FirstOrDefault())}"))
                : T("移动鼠标或用方向键查看每轮数值。", "Hover over the plot or use the arrow keys to see values by epoch.");
            InvalidateVisual();
        }
    }
}
