using System.Collections.Concurrent;
using Omnishelf.Core.Tracking;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Playtime of games that are still running. It's saved every few minutes and once more when Omnishelf
/// closes, so quitting, signing out or a crash in the middle of a game doesn't lose the session.
/// </summary>
public sealed partial class LibraryViewModel
{
    /// <summary>How often a running game's playtime is written to the library file: the most a crash can lose.</summary>
    internal static readonly TimeSpan RunningSaveInterval = TimeSpan.FromMinutes(5);

    /// <summary>Sessions whose latest end isn't known to be in the library file yet, by game and start.</summary>
    private readonly ConcurrentDictionary<(GameKey Key, DateTimeOffset First), DateTimeOffset> unsaved = new();

    private DateTimeOffset runningSaved = DateTimeOffset.MinValue;
    private bool disposed;

    private void NoteUnsaved(PlaySession s)
    {
        if (s is { FirstSeen: { } first, LastSeen: { } last })
        {
            unsaved[(GameKey.Of(s.Game), first)] = last;
        }
    }

    /// <summary>After every process check (on the tracker's thread): remembers the games running now, and saves them when it's time.</summary>
    internal void SaveRunning(IReadOnlyList<PlaySession> running)
    {
        ArgumentNullException.ThrowIfNull(running);
        foreach (var s in running)
        {
            NoteUnsaved(s);
        }

        var now = DateTimeOffset.UtcNow;
        if (running.Count == 0 || now - runningSaved < RunningSaveInterval)
        {
            return;
        }

        runningSaved = now;
        lock (storeLock)
        {
            SaveUnsaved();
        }
    }

    /// <summary>
    /// Writes every session noted so far. Called with the store lock held. Entries stay noted (a running one
    /// grows, and a finished one is dropped by its own save): writing one again only sets the same end.
    /// </summary>
    private void SaveUnsaved()
    {
        if (store is null || storeClosed)
        {
            return;
        }

        foreach (var ((key, first), last) in unsaved)
        {
            try
            {
                store.AddSession(key, first, last);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                // The library file is busy or read-only: tried again next time, and closing must not fail.
                System.Diagnostics.Trace.TraceError($"Saving a running game's playtime failed: {ex.Message}");
            }
        }
    }
}
