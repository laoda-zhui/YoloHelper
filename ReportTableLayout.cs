using System.Windows;
using System.Windows.Controls;

namespace YoloStudio;

internal static class ReportTableLayout
{
    // The dataset check starts collapsed. Seed both the requested and display
    // widths before the first measure, even when there is no viewport yet.
    internal static void Attach(DataGrid grid, double initialWidth)
    {
        grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        var columns = grid.Columns.Select(c => (Column: c,
            Minimum: c.Width.IsAbsolute ? Math.Max(c.MinWidth, c.Width.Value) : c.MinWidth,
            Weight: c.Width.IsStar ? c.Width.Value : 0)).ToArray();
        double minimum = columns.Sum(c => c.Minimum);
        double weight = columns.Sum(c => c.Weight);
        if (weight <= 0) return;

        void Allocate(double available)
        {
            double extra = Math.Max(0, Math.Floor(available) - minimum);
            double used = 0, cumulative = 0;
            foreach (var (column, min, share) in columns)
            {
                cumulative += share;
                double edge = Math.Round(extra * cumulative / weight);
                double width = min + edge - used;
                used = edge;
                if (!column.Width.IsAbsolute || column.Width.DisplayValue != width)
                    column.Width = new DataGridLength(width, DataGridLengthUnitType.Pixel, width, width);
            }
        }

        void Fit()
        {
            if (!grid.IsVisible || grid.ActualWidth <= 0) return;
            double width = grid.ActualWidth - grid.BorderThickness.Left - grid.BorderThickness.Right;
            var viewer = grid.Template?.FindName("DG_ScrollViewer", grid) as ScrollViewer;
            Allocate(viewer is { ViewportWidth: > 0 }
                ? Math.Min(width, viewer.ViewportWidth)
                : width - SystemParameters.VerticalScrollBarWidth);
        }

        Allocate(initialWidth);
        grid.Loaded += (_, _) => Fit();
        grid.IsVisibleChanged += (_, _) => Fit();
        grid.SizeChanged += (_, e) => { if (e.WidthChanged) Fit(); };
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ViewportWidthChange != 0) Fit();
        }));
    }
}
