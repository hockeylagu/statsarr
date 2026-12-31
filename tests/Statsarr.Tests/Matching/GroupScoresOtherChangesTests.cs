using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

/// <summary>Choices together with what else changes: a sync, a link, a user, a service, a day or what is monitored.</summary>
public sealed class GroupScoresOtherChangesTests : GroupScoresTestBase
{
    [Fact]
    public async Task ATorrentThatTwoClientsHaveCountsForBoth()
    {
        using (var db = _library.Factory.CreateDbContext())
        {
            var first = db.TorrentRecords.Include(t => t.Files).AsNoTracking().Single(t => t.Hash == "pack");
            db.QbittorrentInstances.Add(new() { Id = 2, Name = "Second", Url = "http://second" });
            db.TorrentRecords.Add(new() { Hash = "pack", Name = first.Name, State = "stalledUP", SavePath = first.SavePath, ContentPath = "", Category = "", Tags = "", QbittorrentInstanceId = 2, Size = first.Size, AddedOn = first.AddedOn, CompletionOn = 1,
                Files = [.. first.Files.Select(f => new TorrentFileRecord { TorrentHash = "pack", Name = f.Name, Size = f.Size })] });
            await db.SaveChangesAsync();
        }
        await _library.Store.MarkStaleAsync();
        await CheckAsync();
        foreach (var file in new[] { "Left.2003.mkv", "Right.2004.mkv" })
        {
            await _library.Policies.MarkForDeletionAsync([await RowAsync(file)]);
            await CheckAsync();
        }
        await _library.Policies.KeepAsync([await RowAsync("Left.2003.mkv")], null);
        await CheckAsync();
    }

    [Fact]
    public async Task AChoiceStaysWithATitleThatGetsAnotherKey()
    {
        await _library.Policies.SetPolicyAsync((await _library.Matching.GetGroupsAsync(["tmdb:1"])).Single(t => t.FileName == "Alone.2001.mkv"), RetentionPolicyType.KeepForever);
        await CheckAsync();
        // Plex and Radarr no longer know which movie it is, so only its key in Plex is left.
        using (var db = _library.Factory.CreateDbContext())
        {
            await db.PlexMovieRecords.Where(m => m.PlexKey == "m1").ExecuteUpdateAsync(m => m.SetProperty(x => x.TmdbId, (int?)null));
            await db.RadarrMovieRecords.Where(m => m.TmdbId == 1).ExecuteDeleteAsync();
        }
        await _library.Store.MarkStaleAsync();
        await CheckAsync();
        var row = await RowAsync("Alone.2001.mkv");
        Assert.NotEqual("tmdb:1", row.StableKey);
        Assert.True(row.IsPolicyProtected);

        await _library.Policies.UnkeepAsync([row]);
        await CheckAsync();
        Assert.False((await RowAsync("Alone.2001.mkv")).IsPolicyProtected);
    }

    [Fact]
    public async Task AStartFindsWhatASyncSavedBeforeItWasCutOff()
    {
        await _library.Matching.UpdateMatchesAsync();
        using (var db = _library.Factory.CreateDbContext())
        {
            db.PlexMovieRecords.Add(new() { PlexKey = "m99", Title = "Late", Year = 2020, TmdbId = 99, LibraryKey = "1", MediaFiles = [new() { FilePath = "/data/movies/Late/Late.2020.mkv", Size = 1 }] });
            await db.SaveChangesAsync();
        }
        _library.Restart();
        // Nothing says that it is there.
        Assert.DoesNotContain(await _library.Matching.GetMatchSummaryAsync(), t => t.FileName == "Late.2020.mkv");

        // As Program does at each start.
        _library.Store.MarkStale();
        Assert.Contains(await _library.Matching.GetMatchSummaryAsync(), t => t.FileName == "Late.2020.mkv");
        await CheckAsync();
    }

    [Fact]
    public async Task AMatchByHandIsNeverSavedWithoutLinkingAgain()
    {
        await _library.Matching.UpdateMatchesAsync();
        var before = await _library.Store.GetStateAsync();
        using (var db = _library.Factory.CreateDbContext())
        {
            db.ManualMatches.AddRange(new ManualMatch { Id = 1, FileName = "a.mkv" }, new ManualMatch { Id = 2, FileName = "b.mkv" });
            await _library.Store.SaveLinksAsync(db);
        }
        var after = await _library.Store.GetStateAsync();
        Assert.Equal((true, before.Revision + 1), (after.AreLinksStale, after.Revision));

        // What can't be saved changes nothing.
        using var failing = _library.Factory.CreateDbContext();
        failing.ManualMatches.Add(new ManualMatch { Id = 1, FileName = "c.mkv" });
        await Assert.ThrowsAsync<DbUpdateException>(() => _library.Store.SaveLinksAsync(failing));
        Assert.Equal(after.Revision, (await _library.Store.GetStateAsync()).Revision);
    }

    [Fact]
    public async Task AnotherUserServiceOrDayGivesNewScoresToAll()
    {
        Assert.DoesNotContain("REQUESTER", (await RowAsync("Right.2004.mkv")).DeletionRule);
        using (var db = _library.Factory.CreateDbContext())
        {
            db.TautulliHistoryRecords.Add(new() { TautulliRowId = 9000, PlexKey = "m5", User = "plexcarl", WatchedAt = DateTime.UtcNow.AddDays(-600), PercentComplete = 95, Duration = 100 });
            db.SaveChanges();
        }
        await _library.Store.MarkStaleAsync();
        var before = (await RowAsync("Right.2004.mkv")).DeletionRule;
        await _library.Users.AddMappingAsync(new() { SeerUsername = "carl", TautulliUsername = "plexcarl" });
        Assert.NotEqual(before, (await RowAsync("Right.2004.mkv")).DeletionRule);
        await CheckAsync();

        _library.SetHealth(SourceHealthState.Failed);
        Assert.True(await _library.Matching.UpdateMatchesAsync());
        await CheckAsync();
        _library.SetHealth(SourceHealthState.Healthy);
        await CheckAsync();

        // A keep that ended. The scores were made on another day.
        await _library.Policies.KeepAsync([await RowAsync("Alone.2001.mkv")], null, DateOnly.FromDateTime(DateTime.Now));
        Assert.StartsWith("Keep until", (await RowAsync("Alone.2001.mkv")).DeletionRule);
        using (var db = _library.Factory.CreateDbContext())
        {
            await db.RetentionPolicies.ExecuteUpdateAsync(set => set.SetProperty(p => p.KeepUntilDate, DateOnly.FromDateTime(DateTime.Now).AddDays(-1)));
            await db.AppConfigs.ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesScoresKey, "yesterday"));
        }
        Assert.True((await RowAsync("Alone.2001.mkv")).DeletionScore > 0);
        await CheckAsync();
    }

    [Fact]
    public async Task AnotherBuildCalculatesEverythingAgain()
    {
        var before = await NowAsync();
        Assert.False(await _library.Matching.UpdateMatchesAsync());
        using (var db = _library.Factory.CreateDbContext())
        {
            await db.TitleScores.ExecuteUpdateAsync(set => set.SetProperty(s => s.DeletionRule, "The text of an earlier version"));
            await db.AppConfigs.ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesStateKey, "rules26"));
        }
        Assert.True(await _library.Matching.UpdateMatchesAsync());
        Assert.Equal(before, await NowAsync());
    }

    [Fact]
    public async Task MonitoringChangesScoresAndTheEpisodesThatAreListedWithoutAFile()
    {
        var url = "http://sonarr";
        var json = JsonNode.Parse("""
            {"id":12,"title":"Running","tvdbId":12,"path":"/data/tv/Running","status":"continuing","monitored":true,"monitorNewItems":"all","seasons":[
              {"seasonNumber":1,"monitored":true,"statistics":{"episodeFileCount":2}},{"seasonNumber":2,"monitored":true,"statistics":{"episodeFileCount":2}},{"seasonNumber":3,"monitored":true,"statistics":{"episodeFileCount":0}}]}
            """)!.AsObject();
        var sonarr = new Mock<ISonarrClient>();
        sonarr.Setup(c => c.GetSeriesJsonAsync(url, "key", 12, It.IsAny<CancellationToken>())).ReturnsAsync(() => json.DeepClone().AsObject());
        sonarr.Setup(c => c.UpdateSeriesAsync(url, "key", 12, It.IsAny<JsonObject>(), It.IsAny<CancellationToken>())).Callback((string _, string _, int _, JsonObject sent, CancellationToken _) => json = sent.DeepClone().AsObject()).Returns(Task.CompletedTask);
        var monitored = true;
        var radarr = new Mock<IRadarrClient>();
        radarr.Setup(c => c.GetMovieAsync("http://radarr", "key", 2, It.IsAny<CancellationToken>())).ReturnsAsync(() => new RadarrMovieResource { Id = 2, TmdbId = 2, Title = "Twice", Monitored = monitored, MovieFile = new() { Id = 2 } });
        radarr.Setup(c => c.SetMonitoredAsync("http://radarr", "key", 2, It.IsAny<bool>(), It.IsAny<CancellationToken>())).Callback((string _, string _, int _, bool to, CancellationToken _) => monitored = to).Returns(Task.CompletedTask);
        SonarrSeriesRecord show;
        RadarrMovieRecord record;
        using (var db = _library.Factory.CreateDbContext())
        {
            show = db.SonarrSeriesRecords.Single(s => s.TvdbId == 12);
            show.SetMonitoring(json.Deserialize<SonarrSeriesResource>()!);
            db.SaveChanges();
            record = db.RadarrMovieRecords.Single(m => m.TmdbId == 2);
        }
        var service = new MonitoringService(_library.Factory, sonarr.Object, radarr.Object, Mock.Of<ISeerClient>(), NullLogger<MonitoringService>.Instance, _library.Store);
        async Task<int> MissingAsync() => (await _library.Matching.GetMatchSummaryAsync()).Count(r => r.StableKey == "tvdb:12" && r.TotalSize == 0);
        var start = await CheckAsync();
        var missing = await MissingAsync();
        Assert.True(missing > 0);

        var undo = await service.UnmonitorAsync(show);
        Assert.Equal(0, await MissingAsync());
        await CheckAsync();
        await undo();
        Assert.Equal(missing, await MissingAsync());
        Assert.Equal(start, await CheckAsync());

        // Only a score, so nothing is linked again.
        var undoMovie = await service.UnmonitorAsync([record]);
        Assert.False((await _library.Store.GetStateAsync()).AreLinksStale);
        Assert.Contains("Not monitored in Radarr", (await RowAsync("Twice.2002.1080p.mkv")).DeletionRule);
        await CheckAsync();
        await undoMovie();
        Assert.Equal(start, await CheckAsync());
    }
}
