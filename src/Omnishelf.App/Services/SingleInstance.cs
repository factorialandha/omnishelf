namespace Omnishelf.App.Services;

/// <summary>
/// One Omnishelf per Windows session: a second start (say, from the Start menu while the first sits in
/// the notification area) asks the first to show its window, then exits, so two copies never watch
/// launchers or write the same library at once. Both names are in the session's own (Local\) namespace.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\Omnishelf.Instance";
    private const string ShowName = @"Local\Omnishelf.Show";

    private readonly Mutex mutex;
    private readonly EventWaitHandle show;
    private readonly RegisteredWaitHandle? wait;

    private SingleInstance(Mutex mutex, EventWaitHandle show, Action onShow)
    {
        this.mutex = mutex;
        this.show = show;
        wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>
    /// The guard when this is the first copy (<paramref name="onShow"/> runs, on a pool thread, each time
    /// another start asks). <paramref name="alreadyRunning"/> is true after signalling the running copy.
    /// If either name can't be opened (another program holds it with tighter access), Omnishelf runs
    /// without the guard: it's a convenience, so it never stops the app from starting. With
    /// <paramref name="signal"/> false, a second copy exits without asking the first to show itself.
    /// </summary>
    public static SingleInstance? Claim(Action onShow, out bool alreadyRunning, bool signal = true)
    {
        alreadyRunning = false;
        Mutex? mutex = null;
        EventWaitHandle? show = null;
        try
        {
            mutex = new Mutex(initiallyOwned: true, MutexName, out var created);
            show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
            if (created)
            {
                return new SingleInstance(mutex, show, onShow);
            }

            if (signal)
            {
                show.Set();
            }

            alreadyRunning = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException or PlatformNotSupportedException)
        {
            if (mutex is not null)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Not ours (it already existed): nothing to release.
                }
            }
        }

        show?.Dispose();
        mutex?.Dispose();
        return null;
    }

    public void Dispose()
    {
        wait?.Unregister(null);
        show.Dispose();
        mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
