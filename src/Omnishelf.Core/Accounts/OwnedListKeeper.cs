using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Accounts;

/// <summary>How a launcher's list of games that aren't installed went missing.</summary>
public enum OwnedLoss
{
    None,

    /// <summary>The read failed: the launcher's file is damaged or in a format this version doesn't know.</summary>
    Failed,

    /// <summary>The read worked but came back empty, though games were there before: the file moved or changed.</summary>
    Empty,
}

/// <summary>
/// Keeps each launcher's last good game list on this PC. When a launcher changes how it stores the games
/// that aren't installed, the library (and Explore, which leaves out owned games) goes on with that list
/// until Omnishelf can read the new files. The same strict file as an account import, in its own folder:
/// IDs, titles, playtime and last played, nothing about an account.
/// </summary>
public sealed class OwnedListKeeper(AccountImportStore store)
{
    /// <summary>
    /// An empty read counts as a loss only when at least this many saved games are gone. Fewer can be the
    /// player's own doing: a refund, or the last few games installed.
    /// </summary>
    public const int EmptyLossAt = 5;

    /// <summary>An unchanged list is written again after this long, so its date stays true.</summary>
    private static readonly TimeSpan SaveAgainAfter = TimeSpan.FromDays(1);

    /// <summary>
    /// Saves the list from a good read; fills in the saved one after a lost read. With
    /// <paramref name="includeOwned"/> off the saved list is deleted, as those games are not to be listed.
    /// A saved list that can't be written or deleted never costs the scan.
    /// </summary>
    public SourceResult Apply(SourceResult result, bool includeOwned, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Source is not IOwnedGamesSource)
        {
            return result;
        }

        if (!includeOwned)
        {
            Forget(result.Source.Id);
            return result;
        }

        if (result.Status != SourceStatus.Ok)
        {
            return result;
        }

        var saved = store.Load(result.Source.Id);
        var loss = LossOf(result, saved);
        if (loss == OwnedLoss.None)
        {
            Save(result, saved, now);
            return result;
        }

        return AccountMerge.Apply(result, saved, includeOwned) with { OwnedLoss = loss, OwnedListFrom = saved?.ImportedAt };
    }

    /// <summary>Deletes a launcher's saved list (it was turned off).</summary>
    public void Forget(SourceId source)
    {
        try
        {
            if (Directory.Exists(store.Folder))
            {
                store.Forget(source);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next scan.
        }
    }

    internal static OwnedLoss LossOf(SourceResult result, AccountImport? saved)
    {
        if (result.OwnedError is not null)
        {
            return OwnedLoss.Failed;
        }

        if (saved is null || result.Games.Any(g => !g.IsInstalled))
        {
            return OwnedLoss.None;
        }

        var found = result.Games.Select(g => g.ExternalId).ToHashSet(StringComparer.Ordinal);
        return saved.Ids.Count(id => !found.Contains(id)) >= EmptyLossAt ? OwnedLoss.Empty : OwnedLoss.None;
    }

    private void Save(SourceResult result, AccountImport? saved, DateTimeOffset now)
    {
        if (result.Games.Count is 0 or > AccountImport.MaxGames
            || (saved is not null && now - saved.ImportedAt < SaveAgainAfter && now >= saved.ImportedAt && SameGames(result.Games, saved.Games)))
        {
            return;
        }

        try
        {
            store.Save(new AccountImport(result.Source.Id, now,
                [.. result.Games.Select(g => new AccountGame(g.ExternalId, g.Title, g.PlaytimeMinutes, g.LastPlayed, AccountGameExtras.Clean(g.Extra)))]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The older list stays; tried again at the next scan.
        }
    }

    private static bool SameGames(IReadOnlyList<DetectedGame> now, IReadOnlyList<AccountGame> saved) =>
        now.Count == saved.Count && now.Select(g => (g.ExternalId, g.Title)).ToHashSet().SetEquals(saved.Select(g => (g.ExternalId, g.Title)));
}
