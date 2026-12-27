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
        return new DeletionRuleService(users.Object, NullLogger<DeletionRuleService>.Instance, options, policies);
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
        var policies = new RetentionPolicyService(factory);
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
        var policies = new RetentionPolicyService(factory);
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
        var policies = new RetentionPolicyService(factory);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            policies.SetPolicyAsync(CreateMovie(), RetentionPolicyType.KeepUntilDate, keepUntilDate: null));
    }

    [Fact]
    public async Task SetPolicyAsync_AmbiguousOrConflictingEntry_ThrowsInvalidOperationException()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = new RetentionPolicyService(factory);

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
        using var factory = TestDbContextFactory.CreateInMemory();
        var store = new SqliteMatchStore(factory);
        var policies = new RetentionPolicyService(factory, store);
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
        var policies = new RetentionPolicyService(factory);

        var entry = CreateMovie("alias.mkv", tmdbId: null);
        await policies.SetPolicyAsync(entry, RetentionPolicyType.KeepForever);

        // Now entry is matched to Radarr with a TMDB ID
        entry.RadarrMovie = new RadarrMovieRecord { TmdbId = 555, RadarrInstanceId = 1 };
        await policies.RememberAliasesAsync([entry], CancellationToken.None);

        var saved = Assert.Single(await policies.GetPoliciesAsync());
        Assert.Contains("tmdb:555", RetentionPolicyService.PolicyKeys(saved));
    }
}
