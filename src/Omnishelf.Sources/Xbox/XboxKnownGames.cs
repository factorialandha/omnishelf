using Omnishelf.Rules;

namespace Omnishelf.Sources.Xbox;

/// <summary>
/// The offline known-games list for Xbox and Microsoft Store packages (by design: no Xbox
/// sign-in). It comes from the rules bundle: the one built into the app, or a newer signed download.
/// </summary>
public sealed class XboxKnownGames
{
    private readonly IReadOnlySet<string> games;
    private readonly IReadOnlySet<string> notGames;

    public XboxKnownGames(IEnumerable<string> games, IEnumerable<string>? notGames = null)
    {
        this.games = new HashSet<string>(games, StringComparer.OrdinalIgnoreCase);
        this.notGames = new HashSet<string>(notGames ?? [], StringComparer.OrdinalIgnoreCase);
    }

    private XboxKnownGames(RulesBundle rules)
    {
        games = rules.XboxGames;
        notGames = rules.XboxNotGames;
    }

    /// <summary>The list in the rules bundle built into the app.</summary>
    public static XboxKnownGames Embedded { get; } = From(RulesStore.BuiltInBundle);

    public static XboxKnownGames From(RulesBundle rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return new XboxKnownGames(rules);
    }

    public bool IsKnownGame(string familyName) => games.Contains(familyName);

    public bool IsKnownNotGame(string familyName) => notGames.Contains(familyName);

    public int Count => games.Count;
}
