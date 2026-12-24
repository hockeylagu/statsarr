using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests;

public class ReviewAcceptanceTests
{
    private readonly DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private readonly IDbContextFactory<AppDbContext> factory;
    private readonly IUserMappingService users;
    private readonly RetentionPolicyService policies;

    public ReviewAcceptanceTests()
    {
        var f = new Mock<IDbContextFactory<AppDbContext>>();
        f.Setup(x => x.CreateDbContext()).Returns(() => new AppDbContext(options));
        f.Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => new AppDbContext(options));
        factory = f.Object;
        var u = new Mock<IUserMappingService>();
        u.Setup(x => x.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        users = u.Object;
        policies = new(factory);
    }

    private DeletionRuleService Engine(DeletionRuleOptions? config = null, IAppConfigService? app = null) =>
        new(users, NullLogger<DeletionRuleService>.Instance, config, policies, app);

    private static MatchedMediaEntry Movie(string path = "a") => new()
    {
        FileName = path, Status = MatchStatus.PlexOnly,
        PlexMovie = new() { PlexKey = path, AddedAt = DateTime.UtcNow.AddYears(-3) },
        PlexFile = new() { FilePath = path, Size = 100 }
    };

    [Theory]
    [InlineData("forcedUP")]
    [InlineData("forcedDL")]
    public async Task ForcedCrossSeedProtectsTitle(string state)
    {
        var movie = Movie();
        movie.LinkedTorrents.Add(new TorrentRecord { State = state });
        await Engine().PopulateDeletionPrioritiesAsync([movie]);
        Assert.Equal(0, movie.DeletionScore);
    }

    [Fact]
    public async Task LockSurvivesSonarrLinkThenPlexReplacementAndSpecials()
    {
        var e = new MatchedMediaEntry { PlexEpisode = new() { ShowPlexKey = "abc" }, PlexEpisodeFile = new() { Size = 100 } };
        await policies.SetPolicyAsync(e, RetentionPolicyType.KeepForever);
        e.SonarrSeries = new() { TvdbId = 123 };
        await Engine().PopulateDeletionPrioritiesAsync([e]);
        Assert.True(e.IsPolicyProtected);
        e.PlexEpisode = new() { ShowPlexKey = "xyz", SeasonNumber = 0 };
        await Engine().PopulateDeletionPrioritiesAsync([e]);
        Assert.Equal(RetentionPolicyType.KeepForever, e.RetentionPolicy);
    }

    [Fact]
    public async Task TagsDoNotEraseALock()
    {
        var e = Movie();
        e.RadarrMovie = new() { TmdbId = 5, RadarrInstanceId = 1, TagIds = "4" };
        var engine = Engine(new() { RetentionTags = { ["Radarr-1-4"] = "HighReplayValue" } });
        await engine.PopulateDeletionPrioritiesAsync([e]);
        Assert.Equal(RetentionPolicyType.HighReplayValue, e.RetentionPolicy);
        await policies.SetPolicyAsync(e, RetentionPolicyType.KeepForever);
        e.RadarrMovie.TagIds = "";
        await engine.PopulateDeletionPrioritiesAsync([e]);
        Assert.Equal(RetentionPolicyType.KeepForever, e.RetentionPolicy);
    }

    [Fact]
    public async Task CachedScoreRechecksTimeAndFailure()
    {
        var app = new Mock<IAppConfigService>();
        var config = new AppConfig { TautulliUrl = "url", TautulliApiKey = "key", HistoryImported = true, TautulliLastSync = DateTime.UtcNow };
        app.Setup(x => x.GetConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(config);
        var cache = new MediaMatchCache();
        cache.Set([Movie()]);
        var service = new MediaMatchingService(null!, null!, null!, null!, null!, null!, Engine(app: app.Object),
            null!, NullLogger<MediaMatchingService>.Instance, cache);
        Assert.True((await service.GetMatchedMediaAsync()).Single().DeletionScore > 0);
        config.TautulliLastSync = DateTime.UtcNow.AddHours(-49);
        Assert.True((await service.GetMatchedMediaAsync()).Single().IsDeletionPausedDueToStaleSync);
        config.TautulliLastSync = DateTime.UtcNow;
        config.TautulliLastError = "Failed";
        Assert.True((await service.GetMatchedMediaAsync()).Single().IsDeletionPausedDueToStaleSync);
    }

    [Fact]
    public async Task FailedSyncRetainsLastSuccess()
    {
        var previous = DateTime.UtcNow.AddHours(-2);
        using var db = factory.CreateDbContext();
        db.AppConfigs.Add(new() { Id = 1, TautulliUrl = "example", TautulliApiKey = "key", TautulliLastSync = previous });
        await db.SaveChangesAsync();
        var client = new Mock<ITautulliClient>();
        client.Setup(x => x.GetHistoryAsync("example", "key", 0, 100, It.IsAny<Dictionary<string,string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException());
        var service = new TautulliService(client.Object, factory, NullLogger<TautulliService>.Instance);
        await Assert.ThrowsAsync<IOException>(() => service.SyncHistoryAsync());
        var row = (await new ServiceHealthService(factory).GetHealthSummaryAsync()).Items.Single();
        Assert.Equal(SourceHealthState.Failed, row.State);
        Assert.Equal(previous, row.LastSuccessUtc);
        Assert.NotNull(row.LastAttemptUtc);
    }

    [Fact]
    public void AllocationRequiresAllLinksAndUniqueOwner()
    {
        var a = Movie(); var b = Movie("b");
        AllocationVerifier.Assign([a], _ => new("disk:1", 100, 4096, 2));
        Assert.Null(a.VerifiedBytes);
        AllocationVerifier.Assign([a, b], _ => new("disk:1", 100, 4096, 1));
        Assert.Null(b.VerifiedBytes);
        var group = new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [a,b] };
        AllocationVerifier.Assign([group], _ => new("disk:1", 100, 4096, 2));
        Assert.Equal(4096L, group.VerifiedBytes);
        group.DeletionScore = 59;
        Assert.Equal(0, DashboardFilter.Savings([group]));
        group.DeletionScore = 60;
        Assert.Equal(4096, DashboardFilter.Savings([group]));
    }

    [Fact]
    public void PlatformAllocationReadsRealFile()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var path = typeof(ReviewAcceptanceTests).Assembly.Location;
        var allocation = AllocationVerifier.Inspect(path);
        Assert.NotNull(allocation);
        Assert.Equal(new FileInfo(path).Length, allocation.Size);
        Assert.True(allocation.Links > 0);
    }

    [Fact]
    public void ForecastRequiresContinuousFreshSameCapacityAndIndependentVolumes()
    {
        var rows = Enumerable.Range(0, 30).Select(i => new StorageSnapshotRecord
        {
            Source = "A", VolumePath = "/", CapturedAt = DateTime.UtcNow.Date.AddDays(-i),
            TotalBytes = 2000, FreeBytes = 720 + i * 12
        }).ToList();
        Assert.Equal(60, StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);
        rows.Add(new() { Source = "B", VolumePath = "/", TotalBytes = 2000, FreeBytes = 720 });
        Assert.Equal(2, StorageVolumeService.BuildVolumeSummaries(rows).Count);
        rows.RemoveAt(30);
        rows[20].TotalBytes++;
        Assert.Null(StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);
        rows[20].TotalBytes--;
        foreach (var row in rows) row.CapturedAt = row.CapturedAt.AddDays(-4);
        Assert.Null(StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);
        rows[0].CapturedAt = DateTime.UtcNow;
        Assert.Null(StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);
    }

    [Fact]
    public async Task FailedPanelCanRetryWhileOtherPanelsStayReady()
    {
        int attempts = 0;
        var failed = new DashboardPanel("test", () => ++attempts == 1 ? throw new IOException() : Task.CompletedTask);
        var healthy = new DashboardPanel("other", () => Task.CompletedTask);
        await Task.WhenAll(failed.RefreshAsync(), healthy.RefreshAsync());
        Assert.True(healthy.Ready);
        Assert.NotNull(failed.Error);
        await failed.RefreshAsync();
        Assert.True(failed.Ready);
    }

    [Fact]
    public async Task OneEpisodeCannotCompleteSeasonOrRequest()
    {
        var first = new MatchedMediaEntry { PlexEpisode = new() { PlexKey = "1", ShowPlexKey = "s" }, PlexEpisodeFile = new() { Size = 100 } };
        first.TautulliHistory.Add(new() { PlexKey = "1", User = "viewer", PercentComplete = 100, WatchedAt = DateTime.UtcNow.AddYears(-1) });
        var second = new MatchedMediaEntry { PlexEpisode = new() { PlexKey = "2", ShowPlexKey = "s" }, PlexEpisodeFile = new() { Size = 100 } };
        var season = new MatchedMediaEntry { IsSeasonGroup = true, EpisodeCount = 2, GroupedEntries = [first,second],
            PlexEpisode = first.PlexEpisode, SeerRequest = new() { RequestedByUsername = "viewer", CreatedAt = DateTime.UtcNow.AddYears(-2) } };
        await policies.SetPolicyAsync(season, RetentionPolicyType.Disposable);
        await Engine().PopulateDeletionPrioritiesAsync([season]);
        Assert.DoesNotContain(season.DeletionReasons, r => r.Code.Contains("DISPOSABLE") || r.Code is "REQUESTER_COMPLETED" or "SEASON_FINISHED");
    }

    [Fact]
    public void RequestAndActivityDenominatorsExcludeUnknowns()
    {
        var now = DateTime.UtcNow;
        var plays = new[] { new TautulliHistoryRecord { PlexKey = "one", User = "alice", WatchedAt = now, PercentComplete = 90 } }.ToLookup(h => h.PlexKey);
        var movie = new LibraryItem("one", now.AddYears(-1), 1, null, 0, 0);
        var usage = DashboardInsights.Summarize([movie, new("", now, 2, null, 0, 0)], plays, now, 30, true);
        Assert.Equal(new Usage(1,1,0,1,1,1), usage);
        var r = new SeerRequestRecord { Available = true, MediaType = "movie", TmdbId = 1, PlexUsername = "alice", FulfilledAt = now.AddHours(-2), CreatedAt = now.AddDays(-1) };
        var stats = DashboardInsights.SummarizeRequests([r, new() { Available = true }], [], [movie], [], plays,
            Array.Empty<int>().ToLookup(i => (i,i)), true, true);
        Assert.Equal((1,1,1), (stats.Known, stats.Completed, stats.Unmapped));
    }

    [Fact]
    public void MatchingCategoriesPartitionRecordsAndAcceptEitherManager()
    {
        var rows = Enumerable.Repeat(MatchStatus.PlexAndRadarr, 7)
            .Concat(Enumerable.Repeat(MatchStatus.PlexAndSonarr, 69))
            .Concat(new[] { MatchStatus.AllThreeRadarr, MatchStatus.AllThreeSonarr, MatchStatus.PlexAndQbit,
                MatchStatus.RadarrOnly, MatchStatus.SonarrOnly, MatchStatus.QbitOnly, MatchStatus.PlexOnly,
                MatchStatus.RadarrAndQbit, MatchStatus.SonarrAndQbit })
            .Select((s,i) => new MatchedMediaEntry { Status = s, FileName = i.ToString() }).ToList();
        string[] groups = ["matched","missing-plex","missing-arr","missing-torrent","plex-only","arr-only","torrent-only"];
        Assert.All(rows, row => Assert.Single(groups.Where(g => DashboardFilter.Includes(row, g))));
        Assert.Equal(rows.Take(76), rows.Where(r => DashboardFilter.Includes(r, "missing-torrent")));
        Assert.Equal(rows.Skip(76).Take(2), rows.Where(r => DashboardFilter.Includes(r, "matched")));
    }
}
