using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Retention;

public class TitleRowTests
{
    private static MatchedMediaEntry Season(int show, int number, string rule = "", int score = 0, RetentionPolicyType policy = RetentionPolicyType.Standard) => new()
    {
        FileName = $"Show {show} - Season {number:D2}", IsSeasonGroup = true, SeasonNumber = number, EpisodeCount = 1, PlexShowTvdbId = show,
        DeletionRule = rule, DeletionScore = score, DeletionLevel = score > 0 ? DeletionPriority.Critical : DeletionPriority.None, RetentionPolicy = policy,
        VerifiedBytes = 10, CleanupRank = number,
        GroupedEntries = [new() { PlexEpisode = new() { PlexKey = $"{show}-{number}", SeasonNumber = number, EpisodeNumber = 1 }, PlexEpisodeFile = new() { Size = 100 } }]
    };

    [Fact]
    public void AShowIsOneRowWithTheTotalsOfItsSeasons()
    {
        var movie = new MatchedMediaEntry { FileName = "Movie.mkv" };
        var rows = TitleRow.Group([Season(1, 1, "old", 90), movie, Season(1, 2, "old", 90), Season(2, 1)]);

        Assert.Equal(["Show 1", "Movie.mkv", "Show 2 - Season 01"], rows.Select(r => r.Entry.FileName));
        var show = rows[0].Entry;
        Assert.Equal((2, 200L, 20L, 90, 1, 2), (show.Seasons, show.TotalSize, show.VerifiedBytes, show.DeletionScore, show.CleanupRank, show.Watched.Total));
        Assert.Equal(RetentionPolicyService.Keys(rows[0].Parts[0]).First(), RetentionPolicyService.Keys(show).First());
        Assert.Same(movie, rows[1].Entry);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    public void AShowInTwoSonarrsIsMonitoredWhenOneOfThemDoes(bool first, bool second, bool expected)
    {
        LibraryTitle Part(int season, bool monitored) => new(new TitleRecord { StableKey = "tvdb:1", TotalSize = 100, EpisodeCountText = "1" }, [])
        {
            FileName = $"Show - Season {season:D2}", IsSeasonGroup = true, SeasonNumber = season, SonarrSeries = new() { Id = season, TvdbId = 1, Title = "Show", Monitored = monitored }
        };
        var show = Assert.Single(TitleRow.Group([Part(1, first), Part(2, second)])).Entry;
        Assert.Equal(expected, show.IsMonitored);
        Assert.Equal([1, 2], show.AllSeries.Select(s => s.Id).Distinct());
    }

    [Fact]
    public void TheSeasonThatHoldsTheShowBackGivesTheReason()
    {
        var show = Assert.Single(TitleRow.Group([Season(1, 1, $"{DeletionRuleService.WaitingForShow}: Actively seeding"), Season(1, 2, DeletionRuleService.SeedingRule)])).Entry;
        Assert.Equal(DeletionRuleService.SeedingRule, show.DeletionRule);
        Assert.Equal(VerdictKind.NotYet, Verdict.For(show).Kind);
    }

    [Fact]
    public void ASeasonThatIsNotOutYetDoesNotCount()
    {
        var later = new MatchedMediaEntry { FileName = "Show 1 - S02E01 - TBA", SeasonNumber = 2, PlexShowTvdbId = 1, SonarrEpisode = new() { SeasonNumber = 2, Series = new() { TvdbId = 1 } } };
        Assert.Equal(1, Assert.Single(TitleRow.Group([Season(1, 1), later])).Entry.Seasons);
    }

    [Fact]
    public void ASeasonMarkedByHandStandsOnItsOwn()
    {
        var rows = TitleRow.Group([Season(1, 1), Season(1, 2), Season(1, 3, policy: RetentionPolicyType.Delete)]);
        Assert.Equal(["Show 1", "Show 1 - Season 03"], rows.Select(r => r.Entry.FileName));
    }

    private static MatchedMediaEntry File(string name, long size, string rule = DeletionRuleService.SeedingRule, int score = 0, RetentionPolicyType policy = RetentionPolicyType.Standard, int percent = 0) => new()
    {
        FileName = name, PlexMovie = new() { Title = "1917", TmdbId = 1, PlexKey = "m" }, PlexFile = new() { Size = size }, DeletionRule = rule,
        DeletionScore = score, DeletionLevel = score > 0 ? DeletionPriority.Critical : DeletionPriority.None, RetentionPolicy = policy,
        TautulliHistory = percent > 0 ? [new() { User = "Alice", PlexKey = "m", PercentComplete = percent, WatchedAt = DateTime.UtcNow.AddDays(-200) }] : []
    };

    [Fact]
    public void TheFilesOfAMovieAreOneRow()
    {
        var wanted = new MatchedMediaEntry { FileName = "1917", RadarrMovie = new() { TmdbId = 1 } }; // Not downloaded
        var rows = TitleRow.Group([File("1917.1080p.mkv", 30), File("1917.2160p.REMUX.mkv", 70), wanted]);

        Assert.Equal(2, rows.Count);
        Assert.Equal(("1917", 2, 100L, DeletionRuleService.SeedingRule), (rows[0].Entry.FileName, rows[0].Entry.Versions, rows[0].Entry.TotalSize, rows[0].Entry.DeletionRule));
        Assert.All(rows[0].Parts, p => Assert.True(p.IsVersion));
        Assert.False(wanted.IsVersion);
    }

    [Theory]
    [InlineData("", 90, RetentionPolicyType.Standard)]
    [InlineData(DeletionRuleService.SeedingRule, 0, RetentionPolicyType.Delete)]
    [InlineData("Protected: Keep forever", 0, RetentionPolicyType.KeepForever)]
    public void AFileWithAnotherAnswerStandsOnItsOwn(string rule, int score, RetentionPolicyType policy)
    {
        var rows = TitleRow.Group([File("a.1080p.mkv", 1), File("b.2160p.mkv", 1), File("c.1080p.mkv", 1, rule, score, policy)]);
        Assert.Equal(["1917", "c.1080p.mkv"], rows.Select(r => r.Entry.FileName));
        Assert.Equal(3, rows[1].Entry.VersionCount);
    }

    [Fact]
    public void AMovieIsNamedByRadarrThenPlex()
    {
        var movie = File("Bugs.1998.1080p.mkv", 1);
        movie.PlexMovie = new() { Title = "1001 Pattes", Year = 1998 };
        Assert.Equal("1001 Pattes (1998)", movie.Title);
        movie.RadarrMovie = new() { Title = "A Bug's Life", Year = 1998 };
        Assert.Equal("A Bug's Life (1998)", movie.Title);
        movie.VersionCount = 2;
        Assert.Equal("A Bug's Life (1998) · 1080p", TitleRow.NameOf(movie));
        Assert.Equal("Unknown.mkv", TitleRow.NameOf(new MatchedMediaEntry { FileName = "Unknown.mkv" }));
    }

    [Fact]
    public void OnlyAMovieThatSharesItsNameShowsItsYear()
    {
        var names = new MovieNames([("Aladdin", 1992), ("Aladdin", 2019), ("The Boys", 1998), ("Ocean's Eleven", 2001), ("Oceans Eleven", 1960), ("1917", 2019), ("1917", 2019)], ["The Boys"]);
        Assert.Equal(["Aladdin (1992)", "The Boys (1998)", "Ocean's Eleven (2001)", "1917"],
            [names.Of("Aladdin", 1992), names.Of("The Boys", 1998), names.Of("Ocean's Eleven", 2001), names.Of("1917", 2019)]);
        Assert.Equal(["Aladdin (2019) · 4K", "1917 · 4K", "Wonder Woman 1984 · 1080p", "Unknown.mkv", "Show - Season 01 · 1080p"],
            new[] { "Aladdin (2019) · 4K", "1917 (2019) · 4K", "Wonder Woman 1984 (2020) · 1080p", "Unknown.mkv", "Show - Season 01 · 1080p" }.Select(names.Shorten));

        var movie = File("1917.mkv", 1);
        movie.RadarrMovie = new() { Title = "1917", Year = 2019 };
        movie.ShowsYear = false;
        Assert.Equal(("1917", "1917 (2019)"), (movie.Title, movie.FullTitle));
        // Sonarr decides for shows.
        Assert.Equal("Matlock (2024)", new MatchedMediaEntry { FileName = "Matlock (2024)", IsSeasonGroup = true, ShowsYear = false }.Title);
    }

    [Theory]
    [InlineData("Uncharted.2022.2160p.WEB-DL.DD5.1.HEVC-CMRG.mkv", "Uncharted (2022) · 4K")]
    [InlineData("True.Detective.S01.1080p.HMAX.WEB-DL-X", "True Detective - Season 01 · 1080p")]
    [InlineData("The.Rebuild.S03E03.Who.Takes.the.Net.1080p.mkv", "The Rebuild - S03E03 · 1080p")]
    [InlineData("L'Agence  L'immobilier de luxe en famille Saison 1", "L'Agence L'immobilier de luxe en famille - Season 01")]
    [InlineData("Moi Moche et Méchant [1080p] 2010 MULTI.mkv", "Moi Moche et Méchant (2010) · 1080p")]
    [InlineData("SLC Punk (1998) (2160p UHD BluRay x265).mkv", "SLC Punk (1998) · 4K")]
    [InlineData("Wonder.Woman.1984.2020.1080p.mkv", "Wonder Woman 1984 (2020) · 1080p")]
    [InlineData("1917.2019.1080p.REMUX.mkv", "1917 (2019) · 1080p REMUX")]
    [InlineData("Friends.Complete.Series.720p", "Friends.Complete.Series.720p")]
    [InlineData("1883", "1883")]
    public void ADownloadNoServiceKnowsIsNamedFromItsFile(string name, string expected)
    {
        Assert.Equal(expected, new MatchedMediaEntry { FileName = name }.Title);
        Assert.Equal(expected, new TitleSummary { FileName = name }.Title);
    }

    [Theory]
    [InlineData("1917.2019.UHD.BluRay.2160p.DV.HEVC.REMUX-X.mkv", null, "4K REMUX")]
    [InlineData("F1.2025.REPACK.UHD.BluRay.2160p.x265.mp4", null, "4K REPACK")]
    [InlineData("Movie.2019.BluRay.1080p.x264.mp4", "4k", "1080p")]
    [InlineData("Movie.mkv", "4k", "4K")]
    [InlineData("Movie.mkv", "1080", "1080p")]
    [InlineData("Movie.mkv", null, "Movie.mkv")]
    public void AVersionIsNamedByItsQuality(string name, string? plex, string expected) =>
        Assert.Equal(expected, MediaQuality.Of(new MatchedMediaEntry { FileName = name, PlexFile = new() { Resolution = plex! } }));

    [Theory]
    [InlineData("2160p", 2, "1080p + 4K")]
    [InlineData("1080p", 2, "1080p × 2")]
    [InlineData("2160p", 0, null)]
    public void ASeasonNamesItsQualitiesWhenItHasSeveral(string other, int copies, string? expected)
    {
        MatchedMediaEntry Episode(int number, string quality) => new()
        {
            FileName = $"S01E{number:D2}.{quality}.mkv", PlexEpisode = new() { PlexKey = $"e{number}" }, PlexEpisodeFile = new() { Size = 1 }
        };
        var season = new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [Episode(1, "1080p"), Episode(2, "1080p"), .. Enumerable.Range(1, copies).Select(n => Episode(n, other))] };
        Assert.Equal(expected, MediaQuality.VersionsOf(season));
    }

    [Theory]
    [InlineData(12, true)]
    [InlineData(29, true)]
    [InlineData(30, false)]
    [InlineData(64, false)]
    public void AMovieIsOnlyDroppedWhenStoppedEarly(int percent, bool dropped) =>
        Assert.Equal(dropped, WatchProgress.For(File("a.mkv", 1, percent: percent)).IsDropped(DateTime.UtcNow, 90));
}
