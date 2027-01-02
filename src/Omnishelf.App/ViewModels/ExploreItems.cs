using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Omnishelf.App.Resources;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>A game Explore suggests that the player doesn't own: IGDB's cover, a caption and why it's here.</summary>
/// <param name="suggestion">The recommender's pick.</param>
/// <param name="commonSeed">
/// The game most suggestions come from, said once at the top of the page; its "Like …" reason is left off
/// this card when the card has another to show, so every card doesn't repeat it.
/// </param>
/// <param name="listed">On the New or Upcoming list: the card says when, how it fits, and how many follow it.</param>
/// <param name="listKind">Which list it's on.</param>
/// <param name="match">For you: how well it fits the player's profile (New and Upcoming carry theirs in <paramref name="listed"/>).</param>
public sealed partial class SuggestionViewModel(Suggestion suggestion, string? commonSeed = null, DiscoverPick? listed = null,
    DiscoverKind listKind = DiscoverKind.New, TasteMatch? match = null) : ObservableObject
{
    public Suggestion Suggestion { get; } = suggestion;

    /// <summary>The match meter, label and "Matched on" tags; null without a taste profile.</summary>
    public MatchViewModel? Match { get; } = MatchViewModel.From(listed?.Match ?? match);

    public bool HasMatch => Match is not null;

    /// <summary>The New or Upcoming entry this card shows; null for a For you suggestion.</summary>
    public DiscoverPick? Listed { get; } = listed;

    public DiscoverKind ListKind { get; } = listKind;

    public string? CommonSeed { get; } = commonSeed;

    public long IgdbId => Suggestion.Game.IgdbId;

    public string Title => Suggestion.Game.Name;

    public string PlaceholderTitle => Title.ToUpper(CultureInfo.CurrentCulture);

    /// <summary>"2020 · Role-playing (RPG), Indie"; either part can be missing.</summary>
    public string Caption => Listed is { } l ? ExploreText.WhenAndGenre(l, ListKind, DateOnly.FromDateTime(DateTime.Today)) : ExploreText.Caption(Suggestion.Game);

    /// <summary>The (up to) two reasons this card shows.</summary>
    public IReadOnlyList<Reason> Shown { get; } = ExploreText.PickReasons(suggestion.Reasons, commonSeed);

    public string FirstReason => Listed is { } l ? (l.Match is { } m ? ExploreText.Why(m) : ExploreText.Fit(l))
        : Shown.Count > 0 ? ExploreText.Reason(Shown[0], Match?.Value.Level) : "";

    public string? SecondReason => Listed is { } l ? ExploreText.Followers(l) : Shown.Count > 1 ? ExploreText.Reason(Shown[1], Match?.Value.Level) : null;

    public bool HasFirstReason => FirstReason.Length > 0;

    /// <summary>New and Upcoming: the follower line is quieter (text2), like a second reason.</summary>
    public bool IsListed => Listed is not null;

    public bool HasSecondReason => SecondReason is not null;

    /// <summary>The IGDB page, built from a checked slug; the link hides without one.</summary>
    public Uri? IgdbPage => Suggestion.Game.IgdbPage;

    public bool HasIgdbPage => IgdbPage is not null;

    public string AccessibleName => (Listed is not null
        ? Strings.Format(SecondReason is null ? Strings.ExploreSuggestionNameXX : Strings.ExploreListedNameXXX, Title, Caption, FirstReason, SecondReason ?? "")
        : SecondReason is null
        ? Strings.Format(Strings.ExploreSuggestionNameX, Title, FirstReason)
        : Strings.Format(Strings.ExploreSuggestionNameXX, Title, FirstReason, SecondReason))
        + (Match is { } m ? Strings.SentenceBreak + m.AccessibleName : "");

    public string ViewOnIgdbName => Strings.Format(Strings.ViewXOnIgdb, Title);

    /// <summary>The game's best current deal (On sale view); null when it isn't on sale or prices aren't known.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeal), nameof(DealCut), nameof(DealPrice), nameof(DealWas), nameof(DealNote), nameof(HasDealNote),
        nameof(DealUrl), nameof(ViewDealName), nameof(SaleAccessibleName))]
    public partial SaleDeal? Deal { get; set; }

    public bool HasDeal => Deal is not null;

    /// <summary>"−75%".</summary>
    public string DealCut => Deal is { } d ? Strings.Format(Strings.SaleCutX, d.Cut) : "";

    /// <summary>"£4.99 at GOG".</summary>
    public string DealPrice => Deal is { } d ? Strings.Format(Strings.SalePriceAtX, ExploreText.Money(d.Price, d.Currency), d.Shop) : "";

    /// <summary>"was £19.99".</summary>
    public string DealWas => Deal is { } d ? Strings.Format(Strings.WasX, ExploreText.Money(d.Regular, d.Currency)) : "";

    /// <summary>"Lowest price ever · Ends 21 Dec", either part alone, or nothing.</summary>
    public string DealNote => Deal is { } d ? ExploreText.DealNote(d, DateTimeOffset.Now) : "";

    public bool HasDealNote => DealNote.Length > 0;

    public Uri? DealUrl => Deal?.Url;

    public string ViewDealName => Deal is { } d ? Strings.Format(Strings.ViewDealForXAtX, Title, d.Shop) : "";

    /// <summary>
    /// The card's spoken name. On sale: "Pyre, 75% off, $4.99 at GOG, was $19.99, lowest price ever, ends 21 December,
    /// Strong match." (strikethrough isn't spoken, so "was" says it); otherwise the usual name.
    /// </summary>
    public string SaleAccessibleName => Deal is { } d ? ExploreText.DealName(Title, d, Match?.Label, DateTimeOffset.Now) : AccessibleName;

    public string NotInterestedName => Strings.Format(Strings.NotInterestedInX, Title);

    public string OwnThisName => Strings.Format(Strings.IOwnX, Title);

    public string UndoName => Strings.Format(IsMarkedOwned ? Strings.UndoMarkingXAsOwned : Strings.UndoHidingX, Title);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCover))]
    public partial Bitmap? Cover { get; set; }

    public bool HasCover => Cover is not null;

    /// <summary>Not interested was just pressed: the card says so, with Undo, for a few seconds before it goes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowing))]
    public partial bool IsDismissed { get; set; }

    public bool IsShowing => !IsDismissed;

    /// <summary>The card went with I own this, not Not interested: its note and Undo say so.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HiddenNote), nameof(UndoName), nameof(PadUndoHint))]
    public partial bool IsMarkedOwned { get; set; }

    public string HiddenNote => IsMarkedOwned ? Strings.MarkedAsOwned : Strings.HiddenFromExplore;

    /// <summary>TV: the button that made the change undoes it (Y for I own this, X for Not interested).</summary>
    public string PadUndoHint => IsMarkedOwned ? Strings.PressYToUndo : Strings.PressXToUndo;
}

/// <summary>A game the player owns but has barely played, with why Explore picked it.</summary>
public sealed class BacklogPickViewModel(GameTileViewModel tile, BacklogPick pick, TasteMatch? match = null)
{
    /// <summary>How well it fits the player's profile; null without one.</summary>
    public MatchViewModel? Match { get; } = MatchViewModel.From(match);

    public bool HasMatch => Match is not null;

    public GameTileViewModel Tile { get; } = tile;

    public BacklogPick Pick { get; } = pick;

    public string Reason => Pick.Reasons.Count > 0 ? ExploreText.Reason(Pick.Reasons[0], Match?.Value.Level) : "";

    /// <summary>
    /// "Played only 20 min" or "Installed, never played", but only when the launcher shares its playtime.
    /// Otherwise it says what Omnishelf knows, never that the game is unplayed.
    /// </summary>
    public string Status => (Pick.Owned.Played > TimeSpan.Zero, Pick.Owned.PlaytimeKnown) switch
    {
        (true, true) => Strings.Format(Strings.PlayedOnlyX, LibraryViewModel.Duration(Pick.Owned.Played)),
        (true, false) => Strings.Format(Strings.TrackedForX, LibraryViewModel.Duration(Pick.Owned.Played)),
        _ when !Tile.IsInstalled => Strings.OwnedNotInstalled,
        (false, false) => Pick.Owned.LastPlayed is { } t ? GameTileViewModel.LastPlayedText(t) : Strings.InstalledPlaytimeUnknown,
        // Opened, but not for long enough for the launcher to count any time.
        _ => Pick.Owned.LastPlayed is null ? Strings.InstalledNeverPlayed : Strings.InstalledNoPlaytimeYet,
    };

    public string AccessibleName => Strings.Format(Strings.ExploreSuggestionNameXX, Tile.Title, Status, Reason)
        + (Match is { } m ? Strings.SentenceBreak + m.AccessibleName : "");
}

/// <summary>
/// A match as the cards show it: five square steps and a word label in the level's colour (never colour
/// alone), and up to four "Matched on" tags, play time first.
/// </summary>
public sealed class MatchViewModel
{
    private MatchViewModel(TasteMatch match)
    {
        Value = match;
        Criteria = [.. match.Criteria.Take(4).Select(Name)];
    }

    public TasteMatch Value { get; }

    public static MatchViewModel? From(TasteMatch? match) => match is null ? null : new MatchViewModel(match);

    public string Label => Value.Level switch
    {
        MatchLevel.StrongMatch => Strings.StrongMatch,
        MatchLevel.GoodMatch => Strings.GoodMatch,
        MatchLevel.SomeMatch => Strings.SomeMatch,
        _ => Strings.OutsideYourUsual,
    };

    public bool IsStrong => Value.Level == MatchLevel.StrongMatch;

    public bool IsGood => Value.Level == MatchLevel.GoodMatch;

    public bool IsSome => Value.Level == MatchLevel.SomeMatch;

    public bool IsOutside => Value.Level == MatchLevel.OutsideYourUsual;

    public bool Step1 => Value.Steps >= 1;

    public bool Step2 => Value.Steps >= 2;

    public bool Step3 => Value.Steps >= 3;

    public bool Step4 => Value.Steps >= 4;

    public bool Step5 => Value.Steps >= 5;

    /// <summary>"Playtime", "Genre", …: at most four, in the order they count.</summary>
    public IReadOnlyList<string> Criteria { get; }

    public bool HasCriteria => Criteria.Count > 0;

    /// <summary>"Playtime · Genre", for the small shelf tiles.</summary>
    public string CriteriaLine => string.Join(Strings.DotSeparator, Criteria);

    /// <summary>"Strong match, 5 of 5. Matched on playtime, genre, developer."</summary>
    public string AccessibleName => Strings.Format(Strings.XMatchXOf5, Label, Value.Steps)
        + (HasCriteria ? Strings.SentenceBreak + Strings.Format(Strings.MatchedOnX, string.Join(", ", Criteria).ToLower(CultureInfo.CurrentCulture)) : "");

    private static string Name(MatchCriterion c) => c switch
    {
        MatchCriterion.Playtime => Strings.CriterionPlaytime,
        MatchCriterion.Genre => Strings.CriterionGenre,
        MatchCriterion.Developer => Strings.CriterionDeveloper,
        MatchCriterion.Theme => Strings.CriterionTheme,
        _ => Strings.CriterionRating,
    };
}

/// <summary>Turns the recommender's reasons into sentences.</summary>
internal static class ExploreText
{
    /// <summary>
    /// Two reasons for a card. A "Like X" reason for the page's common seed is skipped when another reason
    /// can take its place; a card with nothing else keeps it.
    /// </summary>
    public static IReadOnlyList<Reason> PickReasons(IReadOnlyList<Reason> reasons, string? commonSeed)
    {
        var own = commonSeed is null ? reasons
            : reasons.Where(r => !(r.Kind is ReasonKind.SimilarToPlayed or ReasonKind.SimilarToFavourite && r.Game == commonSeed)).ToList();
        return (own.Count > 0 ? own : reasons).Take(2).ToList();
    }

    /// <summary>The game that most suggestions name first, when it's most of them (at least 3, and over half); else null.</summary>
    public static Reason? CommonSeed(IReadOnlyList<Suggestion> suggestions)
    {
        var top = suggestions
            .Select(s => s.Reasons.Count > 0 ? s.Reasons[0] : null)
            .Where(r => r is { Kind: ReasonKind.SimilarToPlayed or ReasonKind.SimilarToFavourite })
            .GroupBy(r => r!.Game, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();
        return top is not null && top.Count() >= 3 && top.Count() * 2 > suggestions.Count ? top.First() : null;
    }

    /// <summary>The line under NEW TO YOU naming the common seed.</summary>
    public static string SeedNote(Reason seed) => seed.Kind == ReasonKind.SimilarToFavourite
        ? Strings.Format(Strings.MostlyPickedFromXOneOfYourFavourites, seed.Game)
        : Strings.Format(Strings.MostlyPickedFromXXPlayed, seed.Game, Hours(seed.Played));

    /// <summary>A reason in words. Its tags are "like most of what you play" only beside a good match, so the words agree with the meter.</summary>
    public static string Reason(Reason r, MatchLevel? level = null) => r.Kind switch
    {
        ReasonKind.SimilarToPlayed => Strings.Format(Strings.LikeXWhichYouvePlayedForX, r.Game, Hours(r.Played)),
        ReasonKind.SimilarToFavourite => Strings.Format(Strings.LikeXOneOfYourFavourites, r.Game),
        ReasonKind.SameDeveloper => Strings.Format(Strings.FromXWhoMadeX, r.Tag, r.Game),
        ReasonKind.WellRated => Strings.Format(Strings.RatedXOnIgdbXRatings, r.Rating, r.RatingCount),
        _ => r.Tags is { Count: > 0 } tags
            ? Strings.Format(level is MatchLevel.SomeMatch or MatchLevel.OutsideYourUsual ? Strings.XLikeSomeOfWhatYouPlay : Strings.XLikeMostOfWhatYouPlay, string.Join(Strings.AndSeparator, tags))
            : Strings.SimilarToGamesYouPlay,
    };

    /// <summary>
    /// When a listed game is out: "Out 3 Dec", "Coming 14 Feb 2027", "Coming Q1 2027", "Coming 2027", or
    /// "Date not announced". Never more exact than IGDB's date; the year shows when it isn't this one.
    /// </summary>
    public static string When(DiscoverPick l, DiscoverKind kind, DateOnly today)
    {
        if (l.Listed.Game.Released is not { } d)
        {
            return Strings.DateNotAnnounced;
        }

        var culture = CultureInfo.CurrentCulture;
        var date = l.Listed.Precision switch
        {
            DatePrecision.Day => d.ToString(d.Year == today.Year ? "d MMM" : "d MMM yyyy", culture),
            DatePrecision.Month => d.ToString("MMM yyyy", culture),
            DatePrecision.Quarter => Strings.Format(Strings.QuarterXX, ((d.Month - 1) / 3) + 1, d.Year),
            _ => d.Year.ToString(culture),
        };
        return Strings.Format(kind == DiscoverKind.New ? Strings.OutX : Strings.ComingX, date);
    }

    /// <summary>
    /// Why a listed game got its match: the two strongest reasons ("Like Alan Wake 2, which you've played for
    /// 64 h · From Remedy, who made Alan Wake 2"); for a poor match, its genres "which you rarely play".
    /// </summary>
    public static string Why(TasteMatch m)
    {
        if (m.Level != MatchLevel.OutsideYourUsual && m.Reasons.Count > 0)
        {
            return string.Join(Strings.DotSeparator, m.Reasons.Take(2).Select(r => Reason(r, m.Level)));
        }

        // Only genres the player really seldom plays; a weak match on usual ones says those instead.
        return m.RareGenres.Count > 0
            ? Strings.Format(Strings.XWhichYouRarelyPlay, string.Join(Strings.AndSeparator, m.RareGenres.Take(2)))
            : m.Reasons.FirstOrDefault(r => r.Kind == ReasonKind.Tags) is { } usual ? Reason(usual, m.Level)
            : Strings.NotMuchLikeWhatYouPlay;
    }

    /// <summary>The date line; with no taste match, the game's first genre joins it ("Coming 2028 · Adventure").</summary>
    public static string WhenAndGenre(DiscoverPick l, DiscoverKind kind, DateOnly today)
    {
        var when = When(l, kind, today);
        return l.Fits.Count == 0 && l.Listed.Game.Genres.Count > 0 ? Strings.Format(Strings.JoinDot, when, l.Listed.Game.Genres[0]) : when;
    }

    /// <summary>"Fits your taste: Role-playing (RPG)" when it shares a genre the player plays most; else nothing.</summary>
    public static string Fit(DiscoverPick l) => l.Fits.Count > 0
        ? Strings.Format(Strings.FitsYourTasteX, string.Join(Strings.AndSeparator, l.Fits))
        : "";

    /// <summary>Fewer followers than this aren't mentioned: "1 following" reads as a bad sign.</summary>
    public const int MinFollowersShown = 25;

    /// <summary>"1,240 following on IGDB"; null below <see cref="MinFollowersShown"/>.</summary>
    public static string? Followers(DiscoverPick l) => l.Listed.Hypes < MinFollowersShown
        ? null
        : Strings.Format(Strings.XFollowingOnIgdb, l.Listed.Hypes.ToString("N0", CultureInfo.CurrentCulture));

    /// <summary>
    /// A price in its currency: the player's own number format, with the currency's symbol when a culture for
    /// that currency is known ("£4.99"), else the ISO code after the number ("4.99 PLN").
    /// </summary>
    public static string Money(decimal amount, string currency)
    {
        var culture = CultureInfo.CurrentCulture;
        if (SafeRegion()?.ISOCurrencySymbol == currency)
        {
            return amount.ToString("C", culture).Replace(' ', '\u00a0');
        }

        if (CurrencySymbol(currency) is { } symbol)
        {
            var format = (NumberFormatInfo)culture.NumberFormat.Clone();
            format.CurrencySymbol = symbol;
            format.CurrencyDecimalDigits = 2;
            return amount.ToString("C", format).Replace(' ', '\u00a0');
        }

        return amount.ToString("N2", culture) + "\u00a0" + currency;
    }

    private static RegionInfo? SafeRegion()
    {
        try
        {
            return RegionInfo.CurrentRegion;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Symbols = new(StringComparer.Ordinal);

    /// <summary>The symbol a region using this currency writes it with ("$", "€", "£"); null when none is found.</summary>
    internal static string? CurrencySymbol(string currency) => Symbols.GetOrAdd(currency, c =>
    {
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var region = new RegionInfo(culture.Name);
                if (region.ISOCurrencySymbol == c)
                {
                    return region.CurrencySymbol;
                }
            }
            catch (ArgumentException)
            {
                // A culture without a region.
            }
        }

        return null;
    });

    /// <summary>"Pyre, 75% off, $4.99 at GOG, was $19.99, ends 21 December, Strong match."</summary>
    public static string DealName(string title, SaleDeal d, string? match, DateTimeOffset now)
    {
        var parts = new List<string>
        {
            title,
            Strings.Format(Strings.XPercentOff, d.Cut),
            Strings.Format(Strings.SalePriceAtX, Money(d.Price, d.Currency), d.Shop),
            Strings.Format(Strings.WasX, Money(d.Regular, d.Currency)),
        };
        if (d.Low)
        {
            parts.Add(Strings.LowestPriceEverSpoken);
        }

        if (EndsSoon(d, now) is { } end)
        {
            parts.Add(end.Date == now.ToLocalTime().Date ? Strings.EndsTodaySpoken : Strings.Format(Strings.EndsXSpoken, end.ToString("d MMMM", CultureInfo.CurrentCulture)));
        }

        if (match is not null)
        {
            parts.Add(match);
        }

        return string.Join(Strings.ListSeparator, parts) + Strings.SentenceBreak.TrimEnd();
    }

    /// <summary>The end, in local time, when it's still ahead and within a year; null otherwise.</summary>
    private static DateTimeOffset? EndsSoon(SaleDeal d, DateTimeOffset now) =>
        d.Expiry is { } end && end > now && end - now < TimeSpan.FromDays(366) ? end.ToLocalTime() : null;

    /// <summary>"Lowest price ever · Ends 21 Dec": the low first, then the end date (today, or within a year).</summary>
    public static string DealNote(SaleDeal d, DateTimeOffset now)
    {
        var parts = new List<string>();
        if (d.Low)
        {
            parts.Add(Strings.LowestPriceEver);
        }

        if (EndsSoon(d, now) is { } local)
        {
            parts.Add(local.Date == now.ToLocalTime().Date ? Strings.EndsToday
                : Strings.Format(Strings.EndsX, local.ToString(local.Year == now.ToLocalTime().Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture)));
        }

        return string.Join(Strings.DotSeparator, parts);
    }

    public static string Caption(ExploreGame g)
    {
        var year = g.Released?.Year.ToString(CultureInfo.CurrentCulture);
        var genres = g.Genres.Count > 0 ? string.Join(", ", g.Genres.Take(2)) : null;
        return year is not null && genres is not null ? Strings.Format(Strings.JoinDot, year, genres) : year ?? genres ?? "";
    }

    /// <summary>Whole hours from an hour up ("40 h"), so a reason reads easily; minutes below that.</summary>
    internal static string Hours(TimeSpan t) =>
        LibraryViewModel.Duration(t >= TimeSpan.FromHours(1) ? TimeSpan.FromHours(Math.Round(t.TotalHours)) : t);
}
