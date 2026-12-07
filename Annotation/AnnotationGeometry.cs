using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using YoloStudio.Data;

namespace YoloStudio.Annotation;

public sealed class AnnotationSurface : FrameworkElement
{
    internal Action<DrawingContext>? DrawContent { get; set; }

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        DrawContent?.Invoke(drawingContext);
    }
}

public sealed class CategoryColorConverter : IValueConverter
{
    private static readonly Color[] ColorsByClass =
    [
        Color.FromRgb(50, 221, 195), Color.FromRgb(255, 192, 95), Color.FromRgb(144, 177, 255),
        Color.FromRgb(255, 125, 161), Color.FromRgb(175, 213, 111), Color.FromRgb(200, 155, 255),
    ];

    internal static Color GetColor(int id) => ColorsByClass[(int)((uint)id % (uint)ColorsByClass.Length)];

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not int id)
        {
            return Brushes.Transparent;
        }

        var brush = new SolidColorBrush(GetColor(id));
        brush.Freeze();
        return brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

internal static class AnnotationGeometry
{
    public static Point ToPoint(LabelPoint point) => new(point.X, point.Y);

    public static LabelPoint ToLabel(Point point) => new(point.X, point.Y);

    public static Rect Bounds(IReadOnlyList<LabelPoint> points) => new(
        new Point(points.Min(point => point.X), points.Min(point => point.Y)),
        new Point(points.Max(point => point.X), points.Max(point => point.Y)));

    public static Point Center(IReadOnlyList<LabelPoint> points) =>
        new(points.Average(point => point.X), points.Average(point => point.Y));

    public static List<LabelPoint> Rectangle(Point start, Point end, bool oriented)
    {
        var bounds = new Rect(start, end);
        if (!oriented)
        {
            return [ToLabel(bounds.TopLeft), ToLabel(bounds.BottomRight)];
        }

        return [ToLabel(bounds.TopLeft), ToLabel(bounds.TopRight), ToLabel(bounds.BottomRight), ToLabel(bounds.BottomLeft)];
    }

    public static List<LabelPoint> ResizeRectangle(Rect bounds, int handle, Point destination)
    {
        var left = handle is 0 or 6 or 7 ? Math.Min(destination.X, bounds.Right - 1) : bounds.Left;
        var top = handle is 0 or 1 or 2 ? Math.Min(destination.Y, bounds.Bottom - 1) : bounds.Top;
        var right = handle is 2 or 3 or 4 ? Math.Max(destination.X, bounds.Left + 1) : bounds.Right;
        var bottom = handle is 4 or 5 or 6 ? Math.Max(destination.Y, bounds.Top + 1) : bounds.Bottom;
        return [new LabelPoint(left, top), new LabelPoint(right, bottom)];
    }

    public static List<LabelPoint> MoveOrientedCorner(IReadOnlyList<LabelPoint> points, int corner, Point destination)
    {
        var fixedPoint = ToPoint(points[(corner + 2) % 4]);
        var next = (corner + 1) % 4;
        var previous = (corner + 3) % 4;
        var firstAxis = ToPoint(points[next]) - fixedPoint;
        var secondAxis = ToPoint(points[previous]) - fixedPoint;
        firstAxis.Normalize();
        secondAxis.Normalize();

        var displacement = destination - fixedPoint;
        var firstSide = firstAxis * Math.Max(1, Vector.Multiply(displacement, firstAxis));
        var secondSide = secondAxis * Math.Max(1, Vector.Multiply(displacement, secondAxis));
        var result = points.ToList();
        result[next] = ToLabel(fixedPoint + firstSide);
        result[previous] = ToLabel(fixedPoint + secondSide);
        result[corner] = ToLabel(fixedPoint + firstSide + secondSide);
        return result;
    }

    public static List<LabelPoint> Rotate(IReadOnlyList<LabelPoint> points, double degrees)
    {
        var center = Center(points);
        var rotation = new RotateTransform(degrees, center.X, center.Y);
        return points.Select(point => ToLabel(rotation.Transform(ToPoint(point)))).ToList();
    }

    public static bool Contains(IReadOnlyList<LabelPoint> points, Point test, double tolerance)
    {
        if (points.Count == 2)
        {
            var bounds = Bounds(points);
            bounds.Inflate(tolerance, tolerance);
            return bounds.Contains(test);
        }

        var inside = false;
        for (var i = 0; i < points.Count; i++)
        {
            var from = ToPoint(points[i]);
            var to = ToPoint(points[(i + 1) % points.Count]);
            var edge = to - from;
            if (edge.LengthSquared > 0)
            {
                var fraction = Math.Clamp(Vector.Multiply(test - from, edge) / edge.LengthSquared, 0, 1);
                if ((test - (from + fraction * edge)).Length <= tolerance)
                {
                    return true;
                }
            }

            if ((from.Y > test.Y) != (to.Y > test.Y) && test.X < (to.X - from.X) * (test.Y - from.Y) / (to.Y - from.Y) + from.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    public static bool IsValidPolygon(IReadOnlyList<LabelPoint> points)
    {
        if (points.Count < 3)
        {
            return false;
        }

        double area = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var next = (i + 1) % points.Count;
            var first = ToPoint(points[i]);
            var second = ToPoint(points[next]);
            if ((second - first).LengthSquared < 1)
            {
                return false;
            }

            area += first.X * second.Y - second.X * first.Y;
            for (var edge = i + 2; edge < points.Count; edge++)
            {
                if (i == 0 && edge == points.Count - 1)
                {
                    continue;
                }

                if (Intersects(first, second, ToPoint(points[edge]), ToPoint(points[(edge + 1) % points.Count])))
                {
                    return false;
                }
            }
        }

        return Math.Abs(area) >= 2;
    }

    private static bool Intersects(Point a, Point b, Point c, Point d)
    {
        var cpC = Vector.CrossProduct(b - a, c - a);
        var cpD = Vector.CrossProduct(b - a, d - a);
        var cpA = Vector.CrossProduct(d - c, a - c);
        var cpB = Vector.CrossProduct(d - c, b - c);
        return (cpC > 0 && cpD < 0 || cpC < 0 && cpD > 0) && (cpA > 0 && cpB < 0 || cpA < 0 && cpB > 0)
               || OnSegment(a, b, c, cpC) || OnSegment(a, b, d, cpD)
               || OnSegment(c, d, a, cpA) || OnSegment(c, d, b, cpB);
    }

    private static bool OnSegment(Point from, Point to, Point point, double crossProduct) =>
        Math.Abs(crossProduct) < 1e-7
        && point.X >= Math.Min(from.X, to.X) && point.X <= Math.Max(from.X, to.X)
        && point.Y >= Math.Min(from.Y, to.Y) && point.Y <= Math.Max(from.Y, to.Y);
}
