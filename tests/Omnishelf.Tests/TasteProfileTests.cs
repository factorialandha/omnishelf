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
}
