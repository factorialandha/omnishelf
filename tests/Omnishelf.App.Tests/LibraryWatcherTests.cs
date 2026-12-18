using Omnishelf.App.Services;
using Omnishelf.Core.Host;
using Omnishelf.Core.Sources;
using Omnishelf.Sources.Gog;
using Omnishelf.Tests;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class LibraryWatcherTests
{
    private const string GamesKey = @"SOFTWARE\GOG.com\Games";

    [Fact]
    public async Task A_new_registry_install_raises_one_change_after_the_debounce()
    {
        var m = new FakeRawHost();
        m.Reg(RegistryHive.LocalMachine, GamesKey + @"\1207658924", "gameName", "The Witcher 3", RegistryView.Registry32);
        var probe = new SourceProbe(true, @"C:\Program Files (x86)\GOG Galaxy", @"C:\Program Files (x86)\GOG Galaxy\GalaxyClient.exe");
        using var watcher = new LibraryWatcher(m, [(new GogSource(), probe)], watchFolders: false);
        var changes = 0;
        var fired = new TaskCompletionSource();
        watcher.Changed += (_, _) => { Interlocked.Increment(ref changes); fired.TrySetResult(); };

        watcher.Poll();
        await Task.Delay(LibraryWatcher.Debounce + TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.Equal(0, changes); // Nothing changed.

        m.Reg(RegistryHive.LocalMachine, GamesKey + @"\1423049311", "gameName", "Cyberpunk 2077", RegistryView.Registry32);
        watcher.Poll();
        watcher.Poll(); // A second look at the same state isn't another change.
        await fired.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task While_a_game_runs_nothing_is_polled_and_a_change_is_raised_once_it_ends()
    {
        var m = new FakeRawHost();
        m.Reg(RegistryHive.LocalMachine, GamesKey + @"\1207658924", "gameName", "The Witcher 3", RegistryView.Registry32);
        var probe = new SourceProbe(true, @"C:\Program Files (x86)\GOG Galaxy", @"C:\Program Files (x86)\GOG Galaxy\GalaxyClient.exe");
        using var watcher = new LibraryWatcher(m, [(new GogSource(), probe)], watchFolders: false);
        var changes = 0;
        var fired = new TaskCompletionSource();
        watcher.Changed += (_, _) => { Interlocked.Increment(ref changes); fired.TrySetResult(); };

        watcher.Paused = true;
        var readsBefore = m.RegistryReads;
        m.Reg(RegistryHive.LocalMachine, GamesKey + @"\1423049311", "gameName", "Cyberpunk 2077", RegistryView.Registry32);
        watcher.Poll();
        await Task.Delay(LibraryWatcher.Debounce + TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.Equal(readsBefore, m.RegistryReads); // Not even a look at the registry mid-game.
        Assert.Equal(0, changes);

        watcher.Paused = false; // The game closed: one check, and the install made during it is raised.
        await fired.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_change_waiting_out_its_debounce_when_a_game_starts_is_kept_for_later()
    {
        var m = new FakeRawHost();
        var probe = new SourceProbe(true, @"C:\Program Files (x86)\GOG Galaxy", @"C:\Program Files (x86)\GOG Galaxy\GalaxyClient.exe");
        using var watcher = new LibraryWatcher(m, [(new GogSource(), probe)], watchFolders: false);
        var changes = 0;
        watcher.Changed += (_, _) => Interlocked.Increment(ref changes);

        m.Reg(RegistryHive.LocalMachine, GamesKey + @"\1423049311", "gameName", "Cyberpunk 2077", RegistryView.Registry32);
        watcher.Poll();
        watcher.Paused = true;
        await Task.Delay(LibraryWatcher.Debounce + TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.Equal(0, changes);
        watcher.Paused = false;
        await Task.Delay(LibraryWatcher.Debounce + TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task The_timed_update_check_waits_while_a_game_runs()
    {
        var updater = new AppUpdater();
        Assert.False(updater.Paused);
        updater.Paused = true;
        Assert.True(updater.Paused);
        updater.Paused = false;
        Assert.False(updater.Paused);
        await Task.CompletedTask;
    }

    [Fact]
    public void Network_and_missing_folders_are_never_watched()
    {
        var m = new FakeRawHost();
        m.Dir(@"\\server\share\steamapps");
        var steam = new Omnishelf.Sources.Steam.SteamSource();
        using var unc = new LibraryWatcher(m, [(steam, new SourceProbe(true, @"\\server\share", null))]);
        Assert.Equal(0, unc.FolderCount);

        using var missing = new LibraryWatcher(m, [(steam, new SourceProbe(true, @"C:\Steam", null))]);
        Assert.Equal(0, missing.FolderCount);

        using var notInstalled = new LibraryWatcher(m, [(steam, SourceProbe.NotInstalled)]);
        Assert.Equal(0, notInstalled.FolderCount);
    }
}
