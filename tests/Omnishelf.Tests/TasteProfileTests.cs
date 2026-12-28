using Omnishelf.Library;
using Xunit;

namespace Omnishelf.Tests;

public sealed class TasteProfileTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static ExploreGame G(long id, string name, string[]? genres = null, string[]? themes = null, string[]? devs = null,
        double? rating = null, int ratings = 0) =>
        new(id, name, null, null, genres ?? [], themes ?? [], [], devs ?? [], rating, ratings, null);

    private static OwnedGame Own(string title, double hours, ExploreGame game) =>
        new(title, title, TimeSpan.FromHours(hours), hours > 0 ? Now.AddDays(-5) : null, false, new ExploreInfo(game, []));

    // A player who mostly plays action RPGs from one studio, a little strategy, and owns a puzzle game unplayed.
    private static TasteProfile Profile() => TasteProfile.From(
        [
            Own("Big RPG", 300, G(1, "Big RPG", ["Role-playing (RPG)", "Adventure"], ["Fantasy", "Action"], ["Studio A"])),
            Own("Other RPG", 60, G(2, "Other RPG", ["Role-playing (RPG)"], ["Fantasy"], ["Studio B"])),
            Own("Some Strategy", 5, G(3, "Some Strategy", ["Strategy"], ["Warfare"], ["Studio C"])),
            Own("Unplayed Puzzle", 0, G(4, "Unplayed Puzzle", ["Puzzle"], [], ["Studio D"])),
        ], Now)!;

    [Fact]
    public void Needs_three_played_games()
    {
        Assert.Null(TasteProfile.From(
            [Own("a", 10, G(1, "a", ["RPG"])), Own("b", 10, G(2, "b", ["RPG"])), Own("c", 0, G(3, "c", ["RPG"]))], Now));
        Assert.NotNull(TasteProfile.From(
            [Own("a", 10, G(1, "a", ["RPG"])), Own("b", 10, G(2, "b", ["RPG"])), Own("c", 1, G(3, "c", ["RPG"]))], Now));
    }

    [Fact]
    public void Play_time_counts_most()
    {
        var p = Profile();
        // Like the most-played game (IGDB lists it as similar) but outside the usual genres...
        var likeBig = p.Score(G(10, "x", ["Shooter"], devs: ["Nobody"]), ["Big RPG"]);
        // ...beats a game that only matches the top genre.
        var genreOnly = p.Score(G(11, "y", ["Role-playing (RPG)"], devs: ["Nobody"]));
        Assert.True(TasteMatch.PlaytimeWeight > TasteMatch.GenreWeight + TasteMatch.DeveloperWeight);
        Assert.True(likeBig.Value > genreOnly.Value);
        Assert.Equal(MatchCriterion.Playtime, likeBig.Criteria[0]);
        Assert.DoesNotContain(MatchCriterion.Playtime, genreOnly.Criteria);

        // Like a more-played game scores higher than like a less-played one.
        var likeSmall = p.Score(G(12, "z", ["Shooter"], devs: ["Nobody"]), ["Some Strategy"]);
        Assert.True(likeBig.Value > likeSmall.Value);
    }

    [Fact]
    public void More_matched_criteria_score_higher_and_are_listed_in_order()
    {
        var p = Profile();
        var genre = p.Score(G(20, "a", ["Role-playing (RPG)"]));
        var genreTheme = p.Score(G(21, "b", ["Role-playing (RPG)"], ["Fantasy"]));
        var everything = p.Score(G(22, "c", ["Role-playing (RPG)", "Adventure"], ["Fantasy"], ["Studio A"], rating: 92, ratings: 400));
        Assert.True(genreTheme.Value > genre.Value);
        Assert.True(everything.Value > genreTheme.Value);
        Assert.Equal(
            [MatchCriterion.Playtime, MatchCriterion.Genre, MatchCriterion.Developer, MatchCriterion.Theme, MatchCriterion.Rating],
            everything.Criteria);
        Assert.Equal(MatchLevel.StrongMatch, everything.Level);
        Assert.Equal(5, everything.Steps);
    }

    [Fact]
    public void Unrelated_games_are_outside_the_usual_and_unplayed_games_do_not_count()
    {
        var p = Profile();
        var puzzle = p.Score(G(30, "Puzzle like", ["Puzzle"], devs: ["Studio D"]));
        Assert.Equal(MatchLevel.OutsideYourUsual, puzzle.Level);
        Assert.Equal(1, puzzle.Steps);
        Assert.DoesNotContain(MatchCriterion.Developer, puzzle.Criteria);
        Assert.Empty(puzzle.Reasons);
    }

    [Fact]
    public void Levels_and_steps_follow_the_value()
    {
        var p = Profile();
        foreach (var m in new[]
                 {
                     p.Score(G(40, "a", ["Role-playing (RPG)"], ["Fantasy"], ["Studio A"])),
                     p.Score(G(41, "b", ["Role-playing (RPG)"])),
                     p.Score(G(42, "c", ["Strategy"])),
                     p.Score(G(43, "d", ["Sport"])),
                 })
        {
            var expected = m.Value switch
            {
                >= 0.65 => MatchLevel.StrongMatch,
                >= 0.45 => MatchLevel.GoodMatch,
                >= 0.25 => MatchLevel.SomeMatch,
                _ => MatchLevel.OutsideYourUsual,
            };
            Assert.Equal(expected, m.Level);
            Assert.InRange(m.Steps, 1, 5);
        }
    }

    [Fact]
    public void Best_match_order_sorts_new_and_upcoming_by_match()
    {
        var p = Profile();
        DiscoverGame L(long id, string[] genres, int hypes) => new(G(id, "g" + id, genres), hypes, DatePrecision.Day);
        DiscoverGame[] listed = [L(50, ["Sport"], 900), L(51, ["Role-playing (RPG)"], 10), L(52, ["Strategy"], 300)];
        var byFollows = DiscoverList.Pick(listed, [], new HashSet<long>(), [], p);
        Assert.Equal([50L, 51L, 52L], byFollows.Select(x => x.Listed.Game.IgdbId));
        Assert.All(byFollows, x => Assert.NotNull(x.Match));

        var byMatch = DiscoverList.Pick(listed, [], new HashSet<long>(), [], p, bestMatchFirst: true);
        Assert.Equal(51L, byMatch[0].Listed.Game.IgdbId);
        Assert.Equal(50L, byMatch[^1].Listed.Game.IgdbId);

        Assert.All(DiscoverList.Pick(listed, [], new HashSet<long>(), []), x => Assert.Null(x.Match));
    }

    private const string Rpg = "Role-playing (RPG)";

    // The most-played game is a survival RPG; a shooter with far fewer hours is what the shooters below are like.
    private static List<OwnedGame> Mixed() =>
    [
        Own("Survival RPG", 200, G(1, "Survival RPG", [Rpg, "Adventure", "Indie"], ["Action", "Fantasy", "Survival", "Sandbox", "Open world"], ["Studio A"])),
        Own("Tunnel Shooter", 15, G(2, "Tunnel Shooter", ["Shooter", "Adventure"], ["Action", "Science fiction", "Horror", "Survival"], ["Studio B"])),
        Own("Space Shooter", 14, G(3, "Space Shooter", ["Shooter", "Adventure"], ["Action", "Science fiction", "Horror"], ["Studio C"])),
        Own("Racer", 40, G(4, "Racer", ["Racing"], ["Action", "Open world"], ["Studio D"])),
    ];

    private static string? Like(TasteMatch m) => m.Reasons.FirstOrDefault(r => r.Kind == ReasonKind.SimilarToPlayed)?.Game;

    [Fact]
    public void Names_the_closest_game_not_the_most_played()
    {
        var m = TasteProfile.From(Mixed(), Now)!.Score(G(10, "New Shooter", ["Shooter", "Adventure"], ["Action", "Horror", "Survival"]));
        Assert.Equal("Tunnel Shooter", Like(m));
        Assert.DoesNotContain(m.Likes, l => l.Key == "Survival RPG");
    }

    [Fact]
    public void Names_no_game_when_none_is_close()
    {
        // Shares Action, Adventure and Survival with the most-played game, but most of both games is something else.
        var owned = Mixed().Where(o => !o.Title.EndsWith("Shooter", StringComparison.Ordinal))
            .Append(Own("Puzzler", 10, G(5, "Puzzler", ["Puzzle"], ["Comedy"]))).ToList();
        var m = TasteProfile.From(owned, Now)!.Score(G(10, "New Shooter", ["Shooter", "Adventure"], ["Action", "Horror", "Survival"]));
        Assert.Null(Like(m));
        Assert.DoesNotContain(MatchCriterion.Playtime, m.Criteria);
        Assert.NotEqual(MatchLevel.StrongMatch, m.Level);
    }

    [Fact]
    public void Five_shared_tags_beat_two()
    {
        var five = G(1, "Five", ["A", "B", "C"], ["D", "E"]);
        var two = G(2, "Two", ["A", "B"]);
        List<OwnedGame> owned = [Own("Two", 100, two), Own("Five", 20, five), Own("Other", 20, G(3, "Other", ["F"]))];
        var fit = new TagFit(owned);
        var game = G(10, "x", ["A", "B", "C"], ["D", "E"]);
        Assert.Equal(5, fit.Compare(game, five).Shared);
        Assert.True(fit.Compare(game, five).Closeness > fit.Compare(game, two).Closeness);

        var p = TasteProfile.From(owned, Now)!;
        Assert.Equal("Five", Like(p.Score(game)));
        // And the score goes up with every matching tag.
        var scores = new[] { G(11, "1", ["A"]), G(12, "2", ["A", "B"]), G(13, "3", ["A", "B", "C"]), G(14, "4", ["A", "B", "C"], ["D"]), game }
            .Select(g => p.Score(g).Value).ToList();
        Assert.Equal(scores.Order(), scores);
        Assert.Equal(scores.Count, scores.Distinct().Count());
    }

    [Fact]
    public void Rare_tags_count_more_than_common_ones()
    {
        var owned = Enumerable.Range(1, 10).Select(i => Own("g" + i, 10, G(i, "g" + i, ["Adventure"], i == 1 ? ["Stealth"] : ["Action"]))).ToList();
        var fit = new TagFit(owned);
        Assert.True(fit.Rarity("t:Stealth") > fit.Rarity("t:Action"));
        Assert.InRange(fit.Rarity("g:Adventure"), 0.19, 0.21);
        Assert.InRange(fit.Rarity("t:Never seen"), 0.99, 1);
    }

    [Fact]
    public void A_page_does_not_repeat_the_same_like()
    {
        // Two games as close as each other take turns; the scores and order stay as they were.
        var p = TasteProfile.From(Mixed(), Now)!;
        var page = Enumerable.Range(10, 10).Select(i => p.Score(G(i, "s" + i, ["Shooter", "Adventure"], ["Action", "Science fiction", "Horror"]))).ToList();
        Assert.Single(page.Select(Like).Distinct());
        var varied = TasteProfile.VaryLikes(page);
        Assert.Equal(page.Select(m => m.Value), varied.Select(m => m.Value));
        Assert.NotEqual(Like(varied[0]), Like(varied[1]));
        Assert.All(varied.Select(Like).Where(l => l is not null).GroupBy(l => l), g => Assert.InRange(g.Count(), 1, TasteProfile.MaxSameLike));
        // Past the limit a card still says why, with its other reasons.
        Assert.Null(Like(varied[^1]));
        Assert.NotEmpty(varied[^1].Reasons);
    }

    [Fact]
    public void Only_seldom_played_genres_are_called_rare()
    {
        var m = Profile().Score(G(10, "x", [Rpg, "Racing"]));
        Assert.Equal(["Racing"], m.RareGenres);
    }

    [Fact]
    public void A_shared_developer_gets_its_own_line_not_a_like()
    {
        var m = TasteProfile.From(Mixed(), Now)!.Score(G(10, "x", ["Strategy"], devs: ["Studio A"]));
        Assert.Null(Like(m));
        Assert.Contains(m.Reasons, r => r.Kind == ReasonKind.SameDeveloper && r.Game == "Survival RPG");
        Assert.Contains(MatchCriterion.Playtime, m.Criteria);
    }
}
