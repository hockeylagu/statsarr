using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Retention;

public class RetentionPolicyServiceTests
{
    private static DeletionRuleService CreateRuleService(
        RetentionPolicyService policies,
        DeletionRuleOptions? options = null)
    {
        var users = new Mock<IUserMappingService>();
        users.Setup(x => x.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        return Parts.Rules(users.Object, options, policies);
    }

    private static MatchedMediaEntry CreateMovie(string path = "movie.mkv", int? tmdbId = null) => new()
    {
        FileName = path,
        Status = MatchStatus.PlexOnly,
        PlexMovie = new PlexMovieRecord { PlexKey = path, TmdbId = tmdbId, AddedAt = DateTime.UtcNow.AddYears(-3) },
        PlexFile = new PlexMovieFileRecord { FilePath = path, Size = 100 }
    };

    [Fact]
    public async Task LockSurvivesSonarrLinkThenPlexReplacementAndSpecials()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);

        var entry = new MatchedMediaEntry
        {
            PlexEpisode = new PlexEpisodeRecord { ShowPlexKey = "abc" },
            PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 100 }
        };

        await policies.SetPolicyAsync(entry, RetentionPolicyType.KeepForever);
        entry.SonarrSeries = new SonarrSeriesRecord { TvdbId = 123 };
        await engine.PopulateDeletionPrioritiesAsync([entry]);
        Assert.True(entry.IsPolicyProtected);

        entry.PlexEpisode = new PlexEpisodeRecord { ShowPlexKey = "xyz", SeasonNumber = 0 };
        await engine.PopulateDeletionPrioritiesAsync([entry]);
        Assert.Equal(RetentionPolicyType.KeepForever, entry.RetentionPolicy);
    }

    [Fact]
    public async Task TagsDoNotEraseALock()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var entry = CreateMovie();
        entry.RadarrMovie = new RadarrMovieRecord { TmdbId = 5, RadarrInstanceId = 1, TagIds = "4" };

        var engine = CreateRuleService(policies, new DeletionRuleOptions
        {
            RetentionTags = { ["Radarr-1-4"] = "HighReplayValue" }
        });

        await engine.PopulateDeletionPrioritiesAsync([entry]);
        Assert.Equal(RetentionPolicyType.HighReplayValue, entry.RetentionPolicy);

        await policies.SetPolicyAsync(entry, RetentionPolicyType.KeepForever);
        entry.RadarrMovie.TagIds = "";
        await engine.PopulateDeletionPrioritiesAsync([entry]);
        Assert.Equal(RetentionPolicyType.KeepForever, entry.RetentionPolicy);
    }

    [Fact]
    public async Task SetPolicyAsync_KeepUntilDateWithoutDate_ThrowsArgumentException()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            policies.SetPolicyAsync(CreateMovie(), RetentionPolicyType.KeepUntilDate, keepUntilDate: null));
    }

    [Fact]
    public async Task SetPolicyAsync_AmbiguousOrConflictingEntry_ThrowsInvalidOperationException()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);

        var heuristicEntry = CreateMovie("heuristic.mkv", tmdbId: 10);
        heuristicEntry.MatchConfidence = MatchConfidence.Heuristic;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            policies.SetPolicyAsync(heuristicEntry, RetentionPolicyType.KeepForever));

        var conflictingIds = CreateMovie("conflict.mkv", tmdbId: 10);
        conflictingIds.RadarrMovie = new RadarrMovieRecord { TmdbId = 999, RadarrInstanceId = 1 };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            policies.SetPolicyAsync(conflictingIds, RetentionPolicyType.KeepForever));
    }

    [Fact]
    public async Task SetPolicyAsync_ResetToStandardWithoutNotes_RemovesPolicyAndMarksMatchesStale()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        var store = new SqliteMatchStore(factory);
        var policies = Parts.Policies(factory, store);
        var entry = CreateMovie("reset.mkv", tmdbId: 77);

        await policies.SetPolicyAsync(entry, RetentionPolicyType.KeepForever);
        await store.SaveAsync([entry], "state-1");
        Assert.True(await store.IsFreshAsync("state-1"));

        await policies.SetPolicyAsync(entry, RetentionPolicyType.Standard, notes: null);

        Assert.Empty(await policies.GetPoliciesAsync());
        Assert.False(await store.IsFreshAsync("state-1"));
    }

    [Fact]
    public async Task RememberAliasesAsync_PersistsNewAliasForUnambiguousEntriesOnly()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);

        var entry = CreateMovie("alias.mkv", tmdbId: null);
        await policies.SetPolicyAsync(entry, RetentionPolicyType.KeepForever);

        // Now entry is matched to Radarr with a TMDB ID
        entry.RadarrMovie = new RadarrMovieRecord { TmdbId = 555, RadarrInstanceId = 1 };
        await policies.RememberAliasesAsync([entry], CancellationToken.None);

        var saved = Assert.Single(await policies.GetPoliciesAsync());
        Assert.Contains("tmdb:555", TitleKeys.PolicyKeys(saved));
    }

    private static MatchedMediaEntry CreateSeason(int season) => new()
    {
        FileName = $"Friends - Season {season:D2}",
        IsSeasonGroup = true,
        SeasonNumber = season,
        EpisodeCount = 2,
        SonarrSeries = new SonarrSeriesRecord { TvdbId = 7 },
        PlexEpisode = new PlexEpisodeRecord { ShowPlexKey = "friends", SeasonNumber = season },
        GroupedEntries = [.. Enumerable.Range(1, 2).Select(n => new MatchedMediaEntry
        {
            PlexEpisode = new PlexEpisodeRecord { PlexKey = $"{season}-{n}", ShowPlexKey = "friends", SeasonNumber = season, EpisodeNumber = n, AddedAt = DateTime.UtcNow.AddYears(-3) },
            PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 100 }
        })]
    };

    private static TitleSummary Row(MatchedMediaEntry e) => new()
    {
        FileName = e.FileName, IsSeasonGroup = e.IsSeasonGroup, SeasonNumber = e.SeasonNumber, StableKey = TitleKeys.Of(e).First()
    };

    [Fact]
    public async Task KeepingOneSeasonLeavesTheOthersAndCanBeUndone()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        var second = CreateSeason(2);
        var third = CreateSeason(3);

        var key = TitleKeys.ItemKey(Row(second));
        await policies.KeepAsync([Row(second)], " Want to watch ");
        await engine.PopulateDeletionPrioritiesAsync([second, third]);

        Assert.True(second.IsPolicyProtected);
        Assert.Equal("Want to watch", second.RetentionSource);
        Assert.Equal(0, second.DeletionScore);
        Assert.False(third.IsPolicyProtected);
        Assert.StartsWith("Waiting for the rest of the show", third.DeletionRule);

        await policies.DeletePolicyAsync(key);
        await engine.PopulateDeletionPrioritiesAsync([second]);
        Assert.False(second.IsPolicyProtected);
        Assert.True(second.DeletionScore > 0);
    }

    [Fact]
    public async Task KeepingAMovieEndsOnItsDate()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        var movie = CreateMovie(tmdbId: 5);
        var today = DateOnly.FromDateTime(DateTime.Now);

        await policies.KeepAsync([Row(movie)], "Favorite", today.AddMonths(6));
        await engine.PopulateDeletionPrioritiesAsync([movie]);
        Assert.Equal(today.AddMonths(6), movie.RetentionKeepUntil);

        await policies.KeepAsync([Row(movie)], "Favorite", today.AddDays(-1));
        await engine.PopulateDeletionPrioritiesAsync([movie]);
        Assert.False(movie.IsPolicyProtected);
        Assert.Single(await policies.GetPoliciesAsync());
    }

    [Fact]
    public async Task StandardPolicyInTheDetailsPanelReleasesAKeptRow()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var season = CreateSeason(2);
        await policies.KeepAsync([Row(season)], "Favorite");
        await policies.KeepAsync([Row(CreateSeason(3))], "Favorite");

        await policies.SetPolicyAsync(season, RetentionPolicyType.Standard);

        Assert.Equal("Friends - Season 03", Assert.Single(await policies.GetPoliciesAsync()).Title);
    }

    [Fact]
    public async Task AShowRemovedFromNextSeasonsIsNoLongerSuggestedToStop()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        var season = CreateSeason(2);
        var series = season.SonarrSeries!;
        (series.Status, series.Monitored, series.MonitorsNext) = ("continuing", true, true);
        await engine.PopulateDeletionPrioritiesAsync([season]);
        Assert.True(season.ShouldUnmonitor);

        var key = TitleKeys.SkipKey(series);
        await policies.SkipNextSeasonsAsync(series, "Favorite");
        await engine.PopulateDeletionPrioritiesAsync([season]);
        Assert.False(season.ShouldUnmonitor);
        // It is not a choice about deleting the show.
        Assert.False(season.IsPolicyProtected);
        Assert.Equal(("Favorite", "series"), (TitleKeys.SkippedShows(await policies.GetPoliciesAsync(), DateOnly.FromDateTime(DateTime.Now))[key].Notes, (await policies.GetPoliciesAsync())[0].MediaType));

        await policies.SkipNextSeasonsAsync(series, "Favorite", DateOnly.FromDateTime(DateTime.Now).AddDays(-1));
        await engine.PopulateDeletionPrioritiesAsync([season]);
        Assert.True(season.ShouldUnmonitor);
        Assert.Single(await policies.GetPoliciesAsync());

        await policies.DeletePolicyAsync(key);
        Assert.Empty(await policies.GetPoliciesAsync());
    }

    [Fact]
    public async Task KeepingAShowStillSuggestsToStopItsNextSeason()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        var season = CreateSeason(2);
        var series = season.SonarrSeries!;
        // A season shows one of its episodes.
        season.PlexEpisode = season.GroupedEntries[0].PlexEpisode;
        (series.Status, series.Monitored, series.MonitorsNext, series.MonitorsNewSeasons, series.EmptySeasons) = ("continuing", true, true, true, "3");
        await policies.KeepAsync([new TitleSummary { FileName = "Friends", StableKey = policies.ResolveStableKey(season), IsWholeShow = true }], "Favorite");
        await engine.PopulateDeletionPrioritiesAsync([season]);

        Assert.True(season.IsPolicyProtected);
        Assert.Equal(0, season.DeletionScore);
        var next = NextSeason.For([season], DateTime.UtcNow)!;
        Assert.Equal((true, "Unmonitor season 3 and later", "nobody finished season 2 (0 of 2)"), (next.Stop, next.Answer, next.Why));
        Assert.True(next.Monitors(3));
        Assert.False(next.Monitors(2));

        // The choice about its next seasons is another one.
        await policies.SkipNextSeasonsAsync(series, "Want to watch");
        await policies.UnkeepAsync([Row(season)]);
        await engine.PopulateDeletionPrioritiesAsync([season]);
        Assert.False(season.IsPolicyProtected);
        Assert.Equal("Want to watch", Assert.Single(await policies.GetPoliciesAsync()).Notes);
        Assert.Null(NextSeason.For([season], DateTime.UtcNow));
    }

    [Fact]
    public async Task ReleasingASeasonLeavesTheOthersKeptAndMarked()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        await policies.KeepAsync([Row(CreateSeason(1))], "Favorite");
        await policies.KeepAsync([Row(CreateSeason(2))], "Favorite");
        await policies.MarkForDeletionAsync([Row(CreateSeason(3))]);

        await policies.UnkeepAsync([Row(CreateSeason(1)), Row(CreateSeason(3))]);

        Assert.Equal(["Friends - Season 02", "Friends - Season 03"], (await policies.GetPoliciesAsync()).Select(p => p.Title));
    }

    [Fact]
    public async Task ReleasingOnlyASeasonKeepsTheShow()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        List<MatchedMediaEntry> show = [CreateSeason(1), CreateSeason(2)];
        await policies.KeepAsync([Row(show[1])], "Favorite");
        await policies.KeepAsync([new TitleSummary { FileName = "Friends", StableKey = TitleKeys.Of(show[0]).First(), IsWholeShow = true }],
            "Want to watch", DateOnly.FromDateTime(DateTime.Now).AddDays(5));

        await policies.UnkeepAsync([Row(show[1])], onlyThese: true);

        Assert.Equal("Want to watch", Assert.Single(await policies.GetPoliciesAsync()).Notes);
        await engine.PopulateDeletionPrioritiesAsync(show);
        Assert.All(show, s => Assert.True(s.IsPolicyProtected));
    }

    [Fact]
    public async Task TheDetailsKnowWhetherTheShowOrOnlyTheSeasonWasDecided()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        List<MatchedMediaEntry> show = [CreateSeason(1), CreateSeason(2), CreateSeason(3)];
        async Task<DecisionScope> Scope(int season)
        {
            await engine.PopulateDeletionPrioritiesAsync(show);
            return DecisionScope.For(show[season - 1], show, await policies.GetPoliciesAsync());
        }
        const RetentionPolicyType none = RetentionPolicyType.Standard, mark = RetentionPolicyType.Delete, keep = RetentionPolicyType.KeepForever;
        (RetentionPolicyType, RetentionPolicyType, bool) State(DecisionScope s) => (s.Choice, s.PartChoice, s.PartFollows);
        var whole = new TitleSummary { FileName = "Friends", StableKey = TitleKeys.Of(show[0]).First(), IsWholeShow = true };

        Assert.Equal((none, none, false), State(await Scope(1)));

        await policies.MarkForDeletionAsync([Row(show[0])]);
        Assert.Equal((none, mark, false), State(await Scope(1)));
        Assert.Equal((none, none, false), State(await Scope(2)));
        // The show is not marked, so one of the others stands for it.
        Assert.NotEqual(show[0], (await Scope(1)).Title);

        await policies.MarkForDeletionAsync([whole]);
        Assert.Equal((mark, none, true), State(await Scope(2)));

        // Keeping one season is stronger than the mark on the show.
        await policies.KeepAsync([Row(show[1])], "Favorite");
        Assert.Equal((mark, keep, false), State(await Scope(2)));
        Assert.Equal(mark, (await Scope(2)).Title.RetentionPolicy);
        await policies.UnkeepAsync([Row(show[1])]);
        Assert.Equal((mark, none, true), State(await Scope(2)));

        await policies.UnmarkAsync([.. show.Select(Row)]);
        await policies.KeepAsync([whole], "Favorite", DateOnly.FromDateTime(DateTime.Now).AddDays(5));
        Assert.Equal((RetentionPolicyType.KeepUntilDate, none, true), State(await Scope(3)));

        // One season is the whole show, so there is only one thing to decide on.
        Assert.Null(DecisionScope.For(show[0], [show[0]], await policies.GetPoliciesAsync()).Part);
    }

    [Fact]
    public async Task TheDetailsKnowWhetherTheMovieOrOnlyTheVersionWasDecided()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        List<MatchedMediaEntry> files = [CreateMovie("Movie.1080p.mkv", 5), CreateMovie("Movie.2160p.mkv", 5)];
        TitleRow.Group(files);
        async Task<(RetentionPolicyType, RetentionPolicyType, bool)> State(int file)
        {
            await engine.PopulateDeletionPrioritiesAsync(files);
            var scope = DecisionScope.For(files[file], files, await policies.GetPoliciesAsync());
            return (scope.Choice, scope.PartChoice, scope.PartFollows);
        }

        await policies.MarkForDeletionAsync(files[0]);
        Assert.Equal((RetentionPolicyType.Standard, RetentionPolicyType.Delete, false), await State(0));
        Assert.Equal((RetentionPolicyType.Standard, RetentionPolicyType.Standard, false), await State(1));
        // Marked one by one, the movie is marked.
        await policies.MarkForDeletionAsync(files[1]);
        Assert.Equal((RetentionPolicyType.Delete, RetentionPolicyType.Delete, false), await State(1));

        await policies.KeepAsync([new TitleSummary { FileName = "Movie", StableKey = "tmdb:5" }], "Favorite");
        Assert.Equal((RetentionPolicyType.KeepForever, RetentionPolicyType.Standard, true), await State(1));
    }

    [Fact]
    public async Task KeepingNeedsNoReason()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        await policies.KeepAsync([Row(CreateMovie())], " ");
        Assert.Null(Assert.Single(await policies.GetPoliciesAsync()).Notes);
    }

    [Theory]
    [InlineData("Radarr-1 tag 5", ChoiceOrigin.PersonWithReason)]
    [InlineData("Manually checked", ChoiceOrigin.PersonWithReason)]
    [InlineData(null, ChoiceOrigin.Person)]
    [InlineData("", ChoiceOrigin.Tag)]
    public async Task ANoteCanSayAnything_AndOnlyATagIsATag(string? note, ChoiceOrigin origin)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var movie = CreateMovie("up.mkv", 5);
        movie.RadarrMovie = new() { Title = "Up", TmdbId = 5, RadarrInstanceId = 1, TagIds = "5" };
        if (origin != ChoiceOrigin.Tag) await policies.KeepAsync([Row(movie)], note);
        await CreateRuleService(policies, new() { RetentionTags = { ["Radarr-1-5"] = "HighReplayValue" } }).PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal((origin, HoldReason.Kept), (movie.ChosenBy, movie.Hold));
        // A tag can only be removed in Radarr, so only then there is no button to stop keeping it.
        Assert.Equal(origin == ChoiceOrigin.Tag, movie.IsKeptByTag);
    }

    [Fact]
    public async Task UndoTakesBackAllChoicesThatWereMadeTogether()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        var policies = Parts.Policies(factory);
        var (first, second, third) = (Row(CreateSeason(1)), Row(CreateSeason(2)), Row(CreateSeason(3)));
        await policies.KeepAsync([first], "Favorite", new DateOnly(2030, 1, 2));
        await policies.MarkForDeletionAsync([second]);
        var before = await State();

        // Replaces the choice to keep the first. A title that is there twice counts once.
        var undo = await policies.MarkForDeletionAsync([first, third, third]);
        Assert.Equal(3, (await State()).Count);
        var unmark = await policies.UnmarkAsync([first, second]);
        Assert.Single(await State());

        await unmark();
        await undo();
        Assert.Equal(before, await State());

        async Task<List<(string, RetentionPolicyType, DateOnly?, string?, DateTime)>> State() =>
            [.. (await policies.GetPoliciesAsync()).OrderBy(p => p.StableKey).Select(p => (p.StableKey, p.Policy, p.KeepUntilDate, p.Notes, p.UpdatedAt))];
    }

    [Fact]
    public async Task UndoLeavesWhatWasChangedAgainAndSaysSo()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        var policies = Parts.Policies(factory);
        var (first, second) = (Row(CreateSeason(1)), Row(CreateSeason(2)));
        var undo = await policies.MarkForDeletionAsync([first, second]);
        await policies.KeepAsync([second], "Favorite");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(undo);

        Assert.StartsWith(second.FileName, error.Message);
        Assert.Equal((TitleKeys.ItemKey(second), RetentionPolicyType.KeepForever),
            Assert.Single((await policies.GetPoliciesAsync()).Select(p => (p.StableKey, p.Policy))));
    }

    [Fact]
    public async Task AChoiceThatSomeoneElseMakesDuringAnUndoIsNotLostUnnoticed()
    {
        var folder = Directory.CreateTempSubdirectory("statsarr-undo").FullName;
        try
        {
            using var factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(folder, "test.db"));
            var row = Row(CreateSeason(1));
            var real = new SqliteMatchStore(factory);
            Task? other = null;
            var undoing = false;
            // Someone else keeps the title after the undo compared it and before it is saved.
            var store = new Mock<IMatchStore>();
            store.Setup(s => s.SaveChoiceAsync(It.IsAny<AppDbContext>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<CancellationToken>())).Returns(async (AppDbContext db, IReadOnlyCollection<string>? keys, CancellationToken ct) =>
            {
                if (undoing) await Task.WhenAny(other = Task.Run(() => Parts.Policies(factory, real).KeepAsync([row], "Favorite")), Task.Delay(200, ct));
                await real.SaveChoiceAsync(db, keys, ct);
            });
            var undo = await Parts.Policies(factory, store.Object).MarkForDeletionAsync([row]);
            undoing = true;
            await undo();
            // It comes after the undo, or fails when it had already read what the undo then took back.
            var failed = await Record.ExceptionAsync(() => other!);
            var left = (await Parts.Policies(factory).GetPoliciesAsync()).Select(p => p.Policy);
            if (failed == null) Assert.Equal([RetentionPolicyType.KeepForever], left);
            else Assert.IsAssignableFrom<DbUpdateException>(failed);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChoiceOfSomeoneElseMeanwhileStays_AlsoWhenOneOfSeveralFails(bool fails)
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        var (first, second, other) = (Row(CreateSeason(1)), Row(CreateSeason(2)), Row(CreateSeason(3)));
        // Someone else keeps a title after this one started and before it is saved.
        var store = new Mock<IMatchStore>();
        store.Setup(s => s.SaveChoiceAsync(It.IsAny<AppDbContext>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<CancellationToken>())).Returns(async (AppDbContext db, IReadOnlyCollection<string>? _, CancellationToken ct) =>
        {
            await Parts.Policies(factory).KeepAsync([other], "Favorite");
            await db.SaveChangesAsync(ct);
        });
        var policies = new RetentionPolicyService(factory, store.Object, NullLogger<RetentionPolicyService>.Instance);

        if (fails)
        {
            second.FileName = null!; // The database refuses it.
            await Assert.ThrowsAnyAsync<Exception>(() => policies.MarkForDeletionAsync([first, second]));
        }
        else
        {
            var undo = await policies.MarkForDeletionAsync([first, second]);
            Assert.Equal(3, (await policies.GetPoliciesAsync()).Count);
            await undo();
        }

        Assert.Equal((TitleKeys.ItemKey(other), "Favorite"), Assert.Single((await policies.GetPoliciesAsync()).Select(p => (p.StableKey, p.Notes))));
    }

    [Fact]
    public async Task MarkingASeasonForDeletionMovesOnlyThatSeasonOutOfTheSuggestions()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        var second = CreateSeason(2);
        var third = CreateSeason(3);

        var key = TitleKeys.ItemKey(Row(second));
        await policies.MarkForDeletionAsync([Row(second)]);
        await engine.PopulateDeletionPrioritiesAsync([second, third]);

        Assert.True(DashboardFilter.Includes(second, "marked"));
        Assert.False(DashboardFilter.Includes(second, "recommended"));
        Assert.False(second.IsPolicyProtected);
        Assert.True(second.DeletionScore > 0);
        Assert.False(DashboardFilter.Includes(third, "marked"));

        await policies.KeepAsync([Row(second)], "Favorite"); // The last choice counts.
        await engine.PopulateDeletionPrioritiesAsync([second]);
        Assert.True(second.IsPolicyProtected);
        Assert.False(DashboardFilter.Includes(second, "marked"));
    }

    [Theory]
    [InlineData("Never watched, added 3 years ago", "Never watched, added 3 years ago")]
    [InlineData("Tried, then dropped 23 months ago · monitored, may download again", "Tried, then dropped 23 months ago")]
    [InlineData("Started but not finished, last played 7 months ago", "Started but not finished, 7 months ago")]
    [InlineData("4 of 234 episodes watched, 1 started, last played 13 months ago", "4 of 234 episodes watched, 13 months ago")]
    [InlineData("Leftover download", "Leftover download")]
    [InlineData("Not watched in 2 years, added before that · monitored, may download again", "Not watched in 2 years")]
    public void ShortReason_KeepsWhen(string reason, string expected)
    {
        var row = new TitleSummary { TopDeletionReason = reason };
        Assert.Equal(expected, new CleanupItem(row, [row]).ShortReason);
    }

    [Fact]
    public void TheHighestScoreComesFirstThenTheMostSpace()
    {
        TitleSummary Movie(int id, int score, long bytes) => new() { StableKey = $"tmdb:{id}", FileName = $"{id}", TotalSize = bytes, VerifiedBytes = bytes, DeletionScore = score };
        List<TitleSummary> rows = [Movie(1, 65, 900), Movie(2, 83, 100), Movie(3, 83, 200)];
        Assert.Equal(["3", "2", "1"], CleanupItem.Group(rows, rows).Select(i => i.Row.FileName));
    }

    private static List<CleanupItem> Items(List<MatchedMediaEntry> entries, string filter)
    {
        var rows = entries.Select(e =>
        {
            var row = Row(e);
            (row.TotalSize, row.DeletionScore, row.RetentionPolicy) = (e.TotalSize, e.DeletionScore, e.RetentionPolicy);
            return row;
        }).ToList();
        return CleanupItem.Group(rows.Where(r => filter == "all" || DashboardFilter.Includes(r, filter)), rows);
    }

    [Fact]
    public async Task AShowIsMarkedKeptAndReleasedAsOneItem()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        List<MatchedMediaEntry> show = [CreateSeason(1), CreateSeason(2)];
        var item = Assert.Single(Items(show, "all"));
        Assert.Equal(("Friends", 2), (item.Row.FileName, item.Seasons));

        await policies.MarkForDeletionAsync([item.Row]);
        await engine.PopulateDeletionPrioritiesAsync(show);
        Assert.Equal(2, Assert.Single(Items(show, "marked")).Parts.Count);

        await policies.UnmarkAsync(item.Parts);
        Assert.Empty(await policies.GetPoliciesAsync());

        await policies.KeepAsync([item.Row], "Favorite");
        await engine.PopulateDeletionPrioritiesAsync(show);
        Assert.All(show, s => Assert.True(s.IsPolicyProtected));
        // One season cannot lift the protection of the show.
        await Assert.ThrowsAsync<InvalidOperationException>(() => policies.MarkForDeletionAsync(show[0]));
    }

    [Fact]
    public async Task ASeasonMarkedAloneIsListedAlone()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        List<MatchedMediaEntry> show = [CreateSeason(1), CreateSeason(2)];
        await policies.MarkForDeletionAsync(show[0]);
        await CreateRuleService(policies).PopulateDeletionPrioritiesAsync(show);

        var item = Assert.Single(Items(show, "marked"));
        Assert.Equal("Friends - Season 01", item.Row.FileName);
        await policies.UnmarkAsync(item.Parts);
        Assert.Empty(await policies.GetPoliciesAsync());
    }

    [Fact]
    public async Task AMarkEndsWhenTheTitleIsDownloadedAgain()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        var movie = CreateMovie(tmdbId: 5);
        await policies.MarkForDeletionAsync([Row(movie)]);
        await engine.PopulateDeletionPrioritiesAsync([movie]);
        Assert.Equal(RetentionPolicyType.Delete, movie.RetentionPolicy);

        movie.PlexMovie!.AddedAt = DateTime.UtcNow.AddMinutes(1);
        await engine.PopulateDeletionPrioritiesAsync([movie]);
        Assert.Equal(RetentionPolicyType.Standard, movie.RetentionPolicy);
    }

    [Fact]
    public async Task MarkingOneFileOfAMovieLeavesTheOthers()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var engine = CreateRuleService(policies);
        List<MatchedMediaEntry> files = [CreateMovie("Movie.1080p.mkv", 5), CreateMovie("Movie.2160p.mkv", 5)];
        TitleRow.Group(files);
        var records = files.Select(Row).ToList();
        records.ForEach(r => r.TotalSize = 100);

        // From the details panel.
        await policies.MarkForDeletionAsync(files[0]);
        await engine.PopulateDeletionPrioritiesAsync(files);
        Assert.Equal([RetentionPolicyType.Delete, RetentionPolicyType.Standard], files.Select(f => f.RetentionPolicy));

        // The dashboard shows it alone, and can undo it.
        var item = Assert.Single(CleanupItem.Group([records[0]], records));
        Assert.Equal("Movie.1080p.mkv", item.Row.FileName);
        await policies.UnmarkAsync(item.Parts);
        Assert.Empty(await policies.GetPoliciesAsync());

        // Both together are one line, marked file by file and kept as a movie.
        item = Assert.Single(CleanupItem.Group(records, records));
        Assert.Equal(2, item.Versions);
        foreach (var row in item.MarkRows) await policies.MarkForDeletionAsync([row]);
        var better = CreateMovie("Movie.better.mkv", 5);
        await engine.PopulateDeletionPrioritiesAsync([.. files, better]);
        Assert.Equal([RetentionPolicyType.Delete, RetentionPolicyType.Delete, RetentionPolicyType.Standard], files.Append(better).Select(f => f.RetentionPolicy));

        foreach (var row in item.KeepRows) await policies.KeepAsync([row], "Favorite");
        await engine.PopulateDeletionPrioritiesAsync([.. files, better]);
        Assert.All(files.Append(better), f => Assert.Equal(RetentionPolicyType.KeepForever, f.RetentionPolicy));
    }

    [Fact]
    public async Task TheLogSaysWhatWasDecided()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var log = new LogLines<RetentionPolicyService>();
        var policies = Parts.Policies(factory, log: log);
        var movie = CreateMovie("up.mkv", 5);
        var show = new SonarrSeriesRecord { Title = "Friends", TvdbId = 7 };

        await policies.MarkForDeletionAsync([Row(movie)]);
        await policies.KeepAsync([Row(movie)], "Favorite", new DateOnly(2030, 1, 2));
        await policies.UnkeepAsync([Row(movie)]);
        await policies.UnkeepAsync([Row(movie)]);
        await policies.SetPolicyAsync(movie, RetentionPolicyType.Disposable);
        await policies.SetPolicyAsync(movie, RetentionPolicyType.Standard);
        await policies.SkipNextSeasonsAsync(show, "Requested later");
        await policies.DeletePolicyAsync(TitleKeys.SkipKey(show));

        Assert.Equal([
            "Marked for deletion: up.mkv",
            "Kept until 2030-01-02: up.mkv, Favorite (was marked for deletion)",
            "No longer kept until 2030-01-02: up.mkv",
            "Disposable: up.mkv",
            "No longer disposable: up.mkv",
            "Left out of Next seasons: Friends, Requested later",
            "Back in Next seasons: Friends"], log);
    }
}
