using Omnishelf.Core.Host;
using Omnishelf.Core.Sources;

namespace Omnishelf.App.Services;

/// <summary>
/// Notices installs, uninstalls and moves so the library updates within about 10 s without a rescan
/// button (P0). Folders are watched by name only (no file is read); registry keys are polled for
/// their subkey names through each source's own guard; Xbox packages and launchers with nothing to
/// watch are caught by the rescan when the window is activated. Changes are debounced into one
/// <see cref="Changed"/>, raised on a thread-pool thread.
/// While a game runs (<see cref="Paused"/>) nothing is polled and nothing is raised: the registry timer is
/// stopped, and folder events only note that something changed. On resume the keys are checked once and
/// anything noticed meanwhile is raised then, so a game never shares the PC with a rescan.
/// </summary>
public sealed class LibraryWatcher : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    private readonly List<FileSystemWatcher> folders = [];
    private readonly List<(ISource Source, WatchTarget.RegistryKey Key)> keys = [];
    private readonly Dictionary<WatchTarget.RegistryKey, string> fingerprints = [];
    private readonly IRawHost machine;
    private readonly Timer debounce;
    private readonly Timer? poll;
    private readonly Lock gate = new();
    private bool disposed;
    private bool paused;
    private bool missed;
    private bool pending;

    public event EventHandler? Changed;

    /// <param name="machine">The raw host; registry reads go through a <see cref="GuardedHost"/> per source.</param>
    /// <param name="watched">The sources that were scanned (turned-off ones are left out), with their probes.</param>
    /// <param name="watchFolders">False in tests that only exercise the registry poll.</param>
    public LibraryWatcher(IRawHost machine, IEnumerable<(ISource Source, SourceProbe Probe)> watched, bool watchFolders = true)
    {
        this.machine = machine;
        debounce = new Timer(_ => Raise(), null, Timeout.Infinite, Timeout.Infinite);
        foreach (var (source, probe) in watched)
        {
            if (!probe.Installed)
            {
                continue;
            }

            foreach (var target in source.WatchTargets(probe))
            {
                switch (target)
                {
                    case WatchTarget.Folder f when watchFolders:
                        AddFolder(f);
                        break;
                    case WatchTarget.RegistryKey k:
                        keys.Add((source, k));
                        fingerprints[k] = Fingerprint(source, k);
                        break;
                }
            }
        }

        if (keys.Count > 0)
        {
            poll = new Timer(_ => Poll(), null, PollInterval, PollInterval);
        }
    }

    /// <summary>True while a game Omnishelf started is running or starting.</summary>
    public bool Paused
    {
        get
        {
            lock (gate)
            {
                return paused;
            }
        }

        set
        {
            bool resume;
            lock (gate)
            {
                if (disposed || value == paused)
                {
                    return;
                }

                paused = value;
                resume = !value;
                poll?.Change(value ? Timeout.InfiniteTimeSpan : PollInterval, value ? Timeout.InfiniteTimeSpan : PollInterval);
                if (value && pending)
                {
                    // A change was waiting out its debounce: keep it for when the game closes.
                    debounce.Change(Timeout.Infinite, Timeout.Infinite);
                    pending = false;
                    missed = true;
                }
            }

            if (resume)
            {
                // Whatever changed during the game: the keys once, then anything a folder noticed. Off the
                // caller's thread (the UI thread, as the game ends), so the registry walk can't stutter it.
                _ = Task.Run(CatchUp);
            }
        }
    }

    private void CatchUp()
    {
        Poll();
        bool raise;
        lock (gate)
        {
            raise = missed && !paused && !disposed;
            if (raise)
            {
                missed = false;
            }
        }

        if (raise)
        {
            Signal();
        }
    }

    /// <summary>How many folders are watched (for tests and the report).</summary>
    public int FolderCount => folders.Count;

    private void AddFolder(WatchTarget.Folder f)
    {
        // Only a canonical local folder: a UNC path would make Windows contact that server.
        // Nor a denied folder (such as Steam's config), even though only names would be seen.
        if (WinPath.Canonicalize(f.Path) is not { } path || DenyList.IsDenied(path) || !machine.DirectoryExists(path))
        {
            return;
        }

        try
        {
            // On Linux the folder is in Z:\ form; the watcher needs the real path.
            var w = new FileSystemWatcher(HostPlatform.IsLinux ? WinPath.ToPosix(path) ?? path : path, f.Filter)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            w.Created += (_, _) => Signal();
            w.Changed += (_, _) => Signal();
            w.Deleted += (_, _) => Signal();
            w.Renamed += (_, _) => Signal();
            w.Error += (_, _) => Signal(); // Buffer overflow: something changed, rescan.
            w.EnableRaisingEvents = true;
            folders.Add(w);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Not watchable; the activation rescan still covers it.
        }
    }

    /// <summary>Checks the registry keys once (the timer calls this; tests call it directly).</summary>
    internal void Poll()
    {
        lock (gate)
        {
            if (paused)
            {
                return;
            }
        }

        var changed = false;
        foreach (var (source, key) in keys)
        {
            var now = Fingerprint(source, key);
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                if (fingerprints[key] != now)
                {
                    fingerprints[key] = now;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            Signal();
        }
    }

    /// <summary>The key's subkey names in both registry views, read through the source's own guard.</summary>
    private string Fingerprint(ISource source, WatchTarget.RegistryKey key)
    {
        // A fresh guard each time, so its access log doesn't grow while the app runs.
        var host = new GuardedHost(machine, source.ReadPolicy);
        try
        {
            var names = host.ListRegistrySubKeys(key.Hive, RegistryView.Registry64, key.KeyPath)
                .Concat(["|"])
                .Concat(host.ListRegistrySubKeys(key.Hive, RegistryView.Registry32, key.KeyPath));
            return string.Join('\n', names);
        }
#pragma warning disable CA1031 // A key that can't be read is simply "no change"; detection reports the real error.
        catch (Exception)
#pragma warning restore CA1031
        {
            return "";
        }
    }

    private void Signal()
    {
        lock (gate)
        {
            if (paused)
            {
                missed = true;
            }
            else if (!disposed)
            {
                pending = true;
                debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void Raise()
    {
        lock (gate)
        {
            pending = false;
            if (paused)
            {
                missed = true;
                return;
            }

            if (disposed)
            {
                return;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
        }

        poll?.Dispose();
        debounce.Dispose();
        foreach (var w in folders)
        {
            w.Dispose();
        }
    }
}
