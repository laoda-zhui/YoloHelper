using System.Windows;
using System.Windows.Input;

namespace YoloStudio.Annotation;

public partial class AnnotationView
{
    private sealed record PanGesture(MouseButton Button, Point Origin, double X, double Y);

    private PanGesture? pan;

    private void OnCanvasWheel(object sender, MouseWheelEventArgs e)
    {
        if (bitmap is null || drag is not null || pan is not null || e.Delta == 0)
        {
            return;
        }
        if (autoStrokePoints.Count > 0)
        {
            e.Handled = true;
            return;
        }

        ZoomBy(Math.Pow(1.25, e.Delta / 120.0), e.GetPosition(Viewport));
        e.Handled = true;
    }

    private void ZoomBy(double factor, Point? anchor = null)
    {
        if (bitmap is null)
        {
            return;
        }

        var screenPoint = anchor ?? new Point(Viewport.ViewportWidth / 2, Viewport.ViewportHeight / 2);
        var oldPosition = Viewport.TranslatePoint(screenPoint, Surface);
        var imagePoint = new Point(oldPosition.X / zoom, oldPosition.Y / zoom);
        fitImage = false;
        zoom = Math.Clamp(zoom * factor, 0.001, 12);
        UpdateZoom();
        Viewport.UpdateLayout();
        var newPosition = Surface.TranslatePoint(new Point(imagePoint.X * zoom, imagePoint.Y * zoom), Viewport);
        Viewport.ScrollToHorizontalOffset(Viewport.HorizontalOffset + newPosition.X - screenPoint.X);
        Viewport.ScrollToVerticalOffset(Viewport.VerticalOffset + newPosition.Y - screenPoint.Y);
    }

    private void OnPanStart(object sender, MouseButtonEventArgs e)
    {
        var requested = e.ChangedButton == MouseButton.Middle
            || e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space);
        if (!requested || bitmap is null || drag is not null || pan is not null || autoStrokePoints.Count > 0)
        {
            return;
        }

        Surface.Focus();
        if (Viewport.CaptureMouse())
        {
            pan = new PanGesture(e.ChangedButton, e.GetPosition(Viewport), Viewport.HorizontalOffset, Viewport.VerticalOffset);
            Viewport.Cursor = Cursors.Hand;
            Viewport.ForceCursor = true;
        }

        e.Handled = true;
    }

    private void OnPanMove(object sender, MouseEventArgs e)
    {
        if (pan is not { } gesture)
        {
            return;
        }

        var delta = e.GetPosition(Viewport) - gesture.Origin;
        Viewport.ScrollToHorizontalOffset(gesture.X - delta.X);
        Viewport.ScrollToVerticalOffset(gesture.Y - delta.Y);
        e.Handled = true;
    }

    private void OnPanEnd(object sender, MouseButtonEventArgs e)
    {
        if (pan?.Button == e.ChangedButton)
        {
            Viewport.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void OnPanLostCapture(object sender, MouseEventArgs e)
    {
        if (pan is not null && ReferenceEquals(e.OriginalSource, Viewport))
        {
            pan = null;
            Viewport.ClearValue(CursorProperty);
            Viewport.ForceCursor = false;
        }
    }
}
