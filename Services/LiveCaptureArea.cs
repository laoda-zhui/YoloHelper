using System.Windows;
using Drawing = System.Drawing;

namespace YoloStudio.Services;

internal readonly record struct LiveCaptureArea(Drawing.Rectangle Client, Drawing.Rectangle Source)
{
    // Each tile is on a physical monitor and clear of windows above the target.
    // The source is their bounding rectangle. Gaps stay blank in the preview.
    internal Drawing.Rectangle[] Tiles { get; private init; } = [Source];
    internal bool IsPartial => Source != Client || Tiles.Length != 1;

    internal bool TryClip(Drawing.Region visible, out LiveCaptureArea result)
    {
        result = default;
        visible.Intersect(Source);
        using var transform = new Drawing.Drawing2D.Matrix();
        var tiles = visible.GetRegionScans(transform).Select(Drawing.Rectangle.Round).ToArray();
        if (tiles.Length == 0) return false;
        var bounds = tiles.Aggregate(Drawing.Rectangle.Union);
        if (bounds.Width < 2 || bounds.Height < 2) return false;
        result = new LiveCaptureArea(Client, bounds) { Tiles = tiles };
        return true;
    }

    internal bool SameView(LiveCaptureArea other) => Client == other.Client && Source == other.Source &&
        Tiles.AsSpan().SequenceEqual(other.Tiles);

    // Selection coordinates in the picker refer to the cropped image. Persist them
    // relative to the original client so the region follows moves and resizes.
    internal Rect ToClientRegion(Rect selection)
    {
        var (client, source) = this;
        double X(double x) => Math.Clamp((source.Left - client.Left + x * source.Width) / client.Width, 0, 1);
        double Y(double y) => Math.Clamp((source.Top - client.Top + y * source.Height) / client.Height, 0, 1);
        return new Rect(new Point(X(selection.Left), Y(selection.Top)), new Point(X(selection.Right), Y(selection.Bottom)));
    }

    internal Rect? ToPreviewRegion(Rect? selection)
    {
        if (selection is null || !TryCreate(Client, selection, out var requested)) return null;
        var clipped = Drawing.Rectangle.Intersect(Source, requested.Source);
        if (clipped.Width < 2 || clipped.Height < 2 || !Tiles.Any(tile => tile.IntersectsWith(clipped))) return null;
        return new Rect((clipped.Left - Source.Left) / (double)Source.Width,
            (clipped.Top - Source.Top) / (double)Source.Height,
            clipped.Width / (double)Source.Width, clipped.Height / (double)Source.Height);
    }

    public static bool TryCreate(Drawing.Rectangle client, Rect? region, out LiveCaptureArea area)
    {
        area = default;
        if (client.Width <= 0 || client.Height <= 0) return false;

        if (region is not { } selection)
        {
            area = new LiveCaptureArea(client, client);
            return true;
        }

        if (!IsUnitCoordinate(selection.Left) || !IsUnitCoordinate(selection.Top) ||
            !IsUnitCoordinate(selection.Right) || !IsUnitCoordinate(selection.Bottom) ||
            selection.Width <= 0 || selection.Height <= 0)
            return false;

        // A normalized pixel boundary can be one floating-point step off after a round trip.
        int left = (int)Math.Floor(selection.Left * client.Width + 1e-8);
        int top = (int)Math.Floor(selection.Top * client.Height + 1e-8);
        int right = (int)Math.Ceiling(selection.Right * client.Width - 1e-8);
        int bottom = (int)Math.Ceiling(selection.Bottom * client.Height - 1e-8);
        if (right <= left || bottom <= top) return false;
        area = new LiveCaptureArea(client, new Drawing.Rectangle(client.Left + left, client.Top + top, right - left, bottom - top));
        return true;
    }

    public LiveHit ToClient(LiveHit hit)
    {
        if (!IsUnitCoordinate(hit.X) || !IsUnitCoordinate(hit.Y) || Source.IsEmpty)
            return hit with { X = double.NaN, Y = double.NaN };

        // Use pixel centers so rounding cannot send a click just outside the captured rectangle.
        int x = Math.Min(Source.Width - 1, (int)(hit.X * Source.Width));
        int y = Math.Min(Source.Height - 1, (int)(hit.Y * Source.Height));
        int screenX = Source.Left + x, screenY = Source.Top + y;
        if (!Tiles.Any(tile => tile.Contains(screenX, screenY)))
            return hit with { X = double.NaN, Y = double.NaN };
        return hit with
        {
            X = (Source.Left - Client.Left + x + 0.5) / Client.Width,
            Y = (Source.Top - Client.Top + y + 0.5) / Client.Height
        };
    }

    private static bool IsUnitCoordinate(double value) => value is >= 0 and <= 1;
}
