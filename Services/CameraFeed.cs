using System.Windows.Media.Imaging;

namespace YoloStudio.Services;

internal interface ICameraCapture : IAsyncDisposable
{
    Task<BitmapSource> ReadAsync(CancellationToken ct);
}

// All calls and continuations belong to the prediction page's dispatcher.
internal sealed class CameraFeed(
    Func<CameraDevice, CancellationToken, Task<ICameraCapture>> open,
    Action<CameraDevice> opening,
    Action<CameraCaptureException> failed, int fps = 15)
{
    private readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1d / fps);
    private TaskCompletionSource changed = NewSignal();
    private CameraDevice? selected;
    private CancellationTokenSource? captureCancellation;
    private BitmapSource? latest;

    internal long Generation { get; private set; }

    internal void Select(CameraDevice? device)
    {
        selected = device;
        Generation++;
        latest = null;
        captureCancellation?.Cancel();
        Signal();
    }

    internal async Task RunAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var revision = Generation;
            if (selected is { } device)
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                captureCancellation = cancellation;
                try
                {
                    opening(device);
                    await using var capture = await open(device, cancellation.Token);
                    while (!cancellation.IsCancellationRequested)
                    {
                        var frame = await capture.ReadAsync(cancellation.Token);
                        cancellation.Token.ThrowIfCancellationRequested();
                        latest = frame;
                        Signal();
                        await Task.Delay(SampleInterval, cancellation.Token);
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (CameraCaptureException error) when (!cancellation.IsCancellationRequested)
                {
                    Generation++;
                    revision = Generation;
                    latest = null;
                    Signal();
                    failed(error);
                }
                catch (CameraCaptureException) when (cancellation.IsCancellationRequested) { }
                finally { captureCancellation = null; }
            }
            if (revision == Generation) await changed.Task.WaitAsync(ct);
        }
    }

    internal async Task<(BitmapSource Image, long Generation)> ReadAsync(CancellationToken ct)
    {
        while (latest is null) await changed.Task.WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        var frame = latest;
        latest = null;
        return (frame, Generation);
    }

    private void Signal()
    {
        var previous = changed;
        changed = NewSignal();
        previous.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
