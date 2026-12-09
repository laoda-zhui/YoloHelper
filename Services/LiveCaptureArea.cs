using System.Windows;
using Drawing = System.Drawing;

namespace YoloStudio.Services;

internal readonly record struct LiveCaptureArea(Drawing.Rectangle Client, Drawing.Rectangle Source)
{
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

        int left = (int)Math.Floor(selection.Left * client.Width);
        int top = (int)Math.Floor(selection.Top * client.Height);
        int right = (int)Math.Ceiling(selection.Right * client.Width);
        int bottom = (int)Math.Ceiling(selection.Bottom * client.Height);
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
        return hit with
        {
            X = (Source.Left - Client.Left + x + 0.5) / Client.Width,
            Y = (Source.Top - Client.Top + y + 0.5) / Client.Height
        };
    }

    private static bool IsUnitCoordinate(double value) => value is >= 0 and <= 1;
}
