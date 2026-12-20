using System.Text;
using System.Windows.Controls;
using System.Windows.Threading;

namespace YoloStudio;

// Process output may arrive on several threads. Keep one pending UI callback
// per log and cap both the producer queue and the displayed tail.
internal sealed class LogBuffer
{
    private const int Limit = 60_000, Retain = 40_000;
    private readonly TextBox view;
    private readonly StringBuilder lines = new();
    private bool scheduled;
    private bool trimmed;
    private string? deferred;

    internal LogBuffer(TextBox view)
    {
        this.view = view;
        view.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scrolled));
    }

    internal void WriteLine(string message)
    {
        lock (lines)
        {
            lines.AppendLine(message);
            if (lines.Length > Limit)
            {
                lines.Remove(0, lines.Length - Retain);
                trimmed = true;
            }
            if (scheduled) return;
            scheduled = true;
        }
        _ = view.Dispatcher.InvokeAsync(Flush, DispatcherPriority.Background);
    }

    internal void Clear()
    {
        lock (lines)
        {
            lines.Clear();
            trimmed = false;
        }
        deferred = null;
        view.Clear();
    }

    internal string Latest => deferred ?? view.Text;
    private bool AtEnd => view.VerticalOffset + view.ViewportHeight >= view.ExtentHeight - 1;

    private void Flush()
    {
        string batch;
        bool replace;
        lock (lines)
        {
            scheduled = false;
            if (lines.Length == 0) return;
            batch = lines.ToString();
            lines.Clear();
            replace = trimmed;
            trimmed = false;
        }

        if (replace || deferred != null || view.Text.Length + batch.Length > Limit)
        {
            var latest = replace ? batch : Latest + batch;
            SetSnapshot(latest);
            return;
        }
        bool follow = view.Text.Length == 0 || AtEnd;
        view.AppendText(batch);
        if (follow) view.ScrollToEnd();
    }

    // A replacement or truncation would move the lines under the reader.
    // Keep the visible snapshot until the user returns to the bottom.
    internal void SetSnapshot(string text)
    {
        if (text.Length > Limit) text = text[^Retain..];
        if (view.Text.Length != 0 && !AtEnd)
        {
            deferred = text;
            return;
        }
        deferred = null;
        if (text == view.Text) return;
        view.Text = text;
        view.ScrollToEnd();
    }

    private void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (deferred is { } latest && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 1)
        {
            deferred = null;
            view.Text = latest;
            view.ScrollToEnd();
        }
    }
}
