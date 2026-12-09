using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Accounts;

/// <summary>One game as a store account lists it. Pure data, already checked against the source's ID shape.</summary>
/// <param name="ExternalId">The same ID the local source uses for this game (GOG product ID, Battle.net product code).</param>
/// <param name="Title">Display title, already cleaned.</param>
/// <param name="PlaytimeMinutes">The store's playtime figure, or null when the store keeps none.</param>
/// <param name="LastPlayed">When the store last saw the game played, or null.</param>
/// <param name="Extra">
/// IDs the launcher needs to install the game (Epic: <c>namespace</c> and <c>itemId</c>); only keys in
/// <see cref="AccountGameExtras.Allowed"/>, each checked against its pattern.
/// </param>
public sealed record AccountGame(string ExternalId, string Title, int? PlaytimeMinutes = null, DateTimeOffset? LastPlayed = null, IReadOnlyDictionary<string, string>? Extra = null);

/// <summary>The extra IDs an account game may carry, and their shape.</summary>
public static class AccountGameExtras
{
    /// <summary>Keys an import may store: the Epic install URI's parts. Anything else is dropped.</summary>
    public static IReadOnlyList<string> Allowed { get; } = ["namespace", "itemId"];

    /// <summary>Only allowed keys with values of the right shape; null when none are left.</summary>
    public static IReadOnlyDictionary<string, string>? Clean(IReadOnlyDictionary<string, string>? extra)
    {
        if (extra is null)
        {
            return null;
        }

        var kept = extra.Where(e => Allowed.Contains(e.Key) && Omnishelf.Core.Launch.IdPatterns.IsShortEpicPart(e.Value))
            .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        return kept.Count == 0 ? null : kept;
    }
}

/// <summary>
/// What one sign-in imported: the parsed game list only. No account name, e-mail, token or cookie is
/// ever part of it (threat rows T18, T19), so the file it is saved in holds nothing a store session
/// could be rebuilt from.
/// </summary>
/// <param name="OnPcAtImport">
/// IDs this PC already had for the store when the import ran but the account didn't list (a free game,
/// a test build, a title the account site names differently). They are not new since the scan, so
/// they never trigger "sign in again".
/// </param>
public sealed record AccountImport(SourceId Source, DateTimeOffset ImportedAt, IReadOnlyList<AccountGame> Games, IReadOnlyCollection<string>? OnPcAtImport = null)
{
    /// <summary>Most games one import may hold; more is treated as hostile input (as for a local source).</summary>
    public const int MaxGames = 20_000;

    public IReadOnlySet<string> Ids { get; } = Games.Select(g => g.ExternalId).ToHashSet(StringComparer.Ordinal);

    /// <summary>See <c>OnPcAtImport</c>; never null.</summary>
    public IReadOnlySet<string> KnownAtImport { get; } = (OnPcAtImport ?? []).ToHashSet(StringComparer.Ordinal);
}
