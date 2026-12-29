using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Matching;

public class TitleSearchTests
{
    [Theory]
    [InlineData("Uncharted (2022)", "uncharted 2022", true)]
    [InlineData("Uncharted (2022)", "2022 unch", true)]
    [InlineData("Uncharted (2022)", "uncharted 2021", false)]
    [InlineData("Ocean's Eleven (2001)", "oceans eleven", true)]
    [InlineData("Amélie (2001)", "amelie", true)]
    [InlineData("The Office - S02E05 - Halloween", "office s02e05", true)]
    [InlineData("Uncharted (2022)", " ", true)]
    public void FindsEveryWordInAnyOrder(string title, string search, bool found) =>
        Assert.Equal(found, TitleSearch.Fits(TitleSearch.Plain(title), search));

    [Fact]
    public void ShowsTheTitlesThatLookLikeTheFileFirst()
    {
        (string Title, int Year)[] movies = [("Alien", 1979), ("Dune", 1984), ("Dune", 2021), ("Dune Drifter", 2020)];
        var guess = ReleaseName.Read("Dune.2021.2160p.WEB-DL.mkv");

        var found = TitleSearch.Find(movies, "", guess.Title, m => $"{m.Title} {m.Year}", m => [m.Title], m => m.Year == guess.Year);

        Assert.Equal([("Dune", 2021), ("Dune", 1984), ("Dune Drifter", 2020), ("Alien", 1979)], found);
    }

    [Theory]
    [InlineData("Dune.2021.2160p.mkv", "Dune", 2021, null, null)]
    [InlineData("Season 1/The.Office.S02E05.720p.mkv", "The Office", null, 2, 5)]
    [InlineData("Show.S01E03E04.mkv", "Show", null, 1, 3)]
    [InlineData("S01E02.mkv", null, null, 1, 2)]
    [InlineData("movie.mkv", null, null, null, null)]
    public void ReadsWhatAFileNameSays(string name, string? title, int? year, int? season, int? episode) =>
        Assert.Equal((title, year, season, episode), ReleaseName.Read(name));

    [Fact]
    public void EachStatusHasOneListOfItsOwn()
    {
        var rows = Enum.GetValues<MatchStatus>().Select(s => new MatchedMediaEntry { Status = s }).ToList();
        foreach (var row in rows)
            Assert.Equal([row], rows.Where(r => DashboardFilter.Includes(r, DashboardFilter.ListOf(row.Status))));
    }

    [Fact]
    public void ListsWhatIsKeptWhileSeeding()
    {
        Assert.True(DashboardFilter.Includes(new MatchedMediaEntry { DeletionRule = DeletionRuleService.SeedingRule }, "seeding"));
        Assert.False(DashboardFilter.Includes(new MatchedMediaEntry { DeletionRule = "Protected: Added recently" }, "seeding"));
    }

    [Fact]
    public void FiltersOnSizePlaysAndAge()
    {
        var now = new DateTime(2026, 12, 28);
        MatchedMediaEntry Movie(int gb, int daysAgo, int? percent) => new()
        {
            PlexMovie = new PlexMovieRecord { PlexKey = "1", Title = "A", AddedAt = now.AddDays(-daysAgo) },
            PlexFile = new PlexMovieFileRecord { Size = gb * 1024L * 1024 * 1024 },
            TautulliHistory = percent is { } p ? [new TautulliHistoryRecord { PlexKey = "1", User = "a", PercentComplete = p, WatchedAt = now }] : []
        };
        MatchedMediaEntry never = Movie(4, 400, null), stopped = Movie(30, 100, 40), seen = Movie(60, 10, 95);
        MatchedMediaEntry[] all = [never, stopped, seen];
        List<MatchedMediaEntry> Fit(RowFilter filter, bool hasPlays = true) => all.Where(m => filter.Fits(m, hasPlays, now)).ToList();

        Assert.Equal(all, Fit(new(null, null, null)));
        Assert.Equal([stopped, seen], Fit(new(10, null, null)));
        Assert.Equal([never], Fit(new(null, null, 12)));
        Assert.Equal([never], Fit(new(null, RowFilter.Never, null)));
        Assert.Empty(Fit(new(null, RowFilter.Never, null), hasPlays: false));
        Assert.Equal([stopped], Fit(new(null, RowFilter.Started, null)));
        Assert.Equal([seen], Fit(new(null, RowFilter.Finished, null)));
        Assert.Equal(all.Where(m => m.IsDropped), Fit(new(null, RowFilter.Dropped, null)));
        Assert.Equal([stopped], Fit(new(25, RowFilter.Started, 3)));
    }
}
