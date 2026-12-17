using System.Text.RegularExpressions;
using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Launch;

/// <summary>Per-source ID shapes. IDs are checked when they leave a source and again before launch.</summary>
public static partial class IdPatterns
{
    [GeneratedRegex(@"^[0-9]{1,10}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Digits10();

    [GeneratedRegex(@"^[0-9]{1,20}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Digits20();

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{1,128}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex EpicPart();

    [GeneratedRegex(@"^[A-Za-z0-9.\-]{1,100}_[a-z0-9]{13}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex PackageFamily();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]{1,64}(,[A-Za-z0-9._\-]{1,64}){0,19}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex EaOfferIds();

    [GeneratedRegex(@"^[A-Za-z0-9.\-_]{1,100}_[a-z0-9]{13}![A-Za-z][A-Za-z0-9.]{0,63}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Aumid();

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{1,64}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex ShortEpicPart();

    [GeneratedRegex(@"^amzn1\.adg\.product\.[A-Za-z0-9\-]{1,64}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex AmazonId();

    // Riot: "<product>.<patchline>", as in the Metadata folder names (valorant.live, league_of_legends.live).
    [GeneratedRegex(@"^[a-z0-9_]{1,40}\.[a-z0-9_]{1,20}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex RiotId();

    // Rockstar title IDs (gta5, rdr2, gta5_gen9).
    [GeneratedRegex(@"^[a-z0-9_]{1,32}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex RockstarId();

    // Heroic (Linux): "<runner>.<app name>", runner one of Heroic's four (Epic via Legendary, GOG, Amazon via Nile, added).
    [GeneratedRegex(@"^(legendary|gog|nile|sideload)\.[A-Za-z0-9._\-]{1,96}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex HeroicId();

    [GeneratedRegex(@"^m[0-9a-f]{12}\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex ManualId();

    /// <summary>A new ID for a game the user adds: "m" and 12 random hex digits.</summary>
    public static string NewManualId() => "m" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6));

    public static bool IsEpicPart(string value) => EpicPart().IsMatch(value);

    /// <summary>Owned (not installed) Epic games: catalog parts are held to 64 characters.</summary>
    public static bool IsShortEpicPart(string value) => ShortEpicPart().IsMatch(value);

    public static bool IsDigits(string value) => Digits20().IsMatch(value);

    public static bool IsEaOfferIds(string value) => EaOfferIds().IsMatch(value);

    public static bool IsAumid(string value) => Aumid().IsMatch(value);

    /// <summary>A Rockstar title ID's shape, also used for title IDs in the rules bundle.</summary>
    public static bool IsRockstarTitle(string value) => RockstarId().IsMatch(value);

    /// <summary>True when <paramref name="id"/> has the shape of an external ID for <paramref name="source"/>.</summary>
    public static bool IsValid(SourceId source, string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        return source.Value switch
        {
            "steam" => Digits10().IsMatch(id),
            "ubisoft" => Digits10().IsMatch(id),
            "gog" => Digits20().IsMatch(id),
            "epic" => EpicPart().IsMatch(id),
            "xbox" => PackageFamily().IsMatch(id),
            "ea" => EaOfferIds().IsMatch(id),
            "battlenet" => BattleNetProducts.ByCode(id) is not null,
            "amazon" => AmazonId().IsMatch(id),
            "itch" => Digits20().IsMatch(id),
            "riot" => RiotId().IsMatch(id),
            "rockstar" => RockstarId().IsMatch(id),
            "manual" => ManualId().IsMatch(id),
            "heroic" => HeroicId().IsMatch(id),
            "lutris" => Digits10().IsMatch(id),
            _ => false,
        };
    }
}
