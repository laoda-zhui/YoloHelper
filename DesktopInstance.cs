namespace YoloStudio;

internal sealed class DesktopInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activation;
    private RegisteredWaitHandle? listener;
    private bool ownsMutex;

    internal DesktopInstance(string name)
    {
        mutex = new Mutex(false, name);
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
    }

    internal bool TryAcquire()
    {
        try { ownsMutex = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) activation.Set();
        return ownsMutex;
    }

    internal void Listen(Action activate) => listener = ThreadPool.RegisterWaitForSingleObject(activation,
        (_, _) => activate(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        listener?.Unregister(null);
        if (ownsMutex) mutex.ReleaseMutex();
        activation.Dispose();
        mutex.Dispose();
    }
}
