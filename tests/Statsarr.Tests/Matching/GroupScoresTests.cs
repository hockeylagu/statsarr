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

/// <summary>After a choice only the titles it can change are calculated again. That must give the same as calculating everything.</summary>
public sealed class GroupScoresTests : IDisposable
{
    private readonly TestLibrary _library = new();

    public void Dispose() => _library.Dispose();

    private static string Text(MatchedMediaEntry e) => JsonSerializer.Serialize(new
    {
        Key = RetentionPolicyService.Keys(e).First(), e.FileName, e.Title, e.Status, e.TotalSize, e.IsMonitored, Files = e.GroupedEntries.Select(g => g.FileName), Plays = e.TautulliHistory.Count,
        e.DeletionLevel, e.DeletionScore, e.ShownScore, e.DeletionRule, e.DeletionReasons, e.VerifiedBytes, e.RetentionPolicy, e.RetentionKeepUntil, e.RetentionSource,
        e.IsSuggestedFavorite, e.IsDeletionPausedDueToStaleSync, e.IsDropped, e.ShouldUnmonitor
    });

    private async Task<List<string>> NowAsync() => [.. (await _library.Matching.GetMatchedMediaAsync()).Select(Text).Order(StringComparer.Ordinal)];

    private async Task<List<string>> RowsAsync() => [.. (await _library.Matching.GetMatchSummaryAsync())
        .Select(r => JsonSerializer.Serialize(new { r.StableKey, r.FileName, r.Title, r.TotalSize, r.VerifiedBytes, r.DeletionScore, r.DeletionLevel, r.DeletionRule, r.TopDeletionReason, r.RetentionPolicy, r.RetentionKeepUntil, r.IsPolicyProtected, r.ShouldUnmonitor }))
        .Order(StringComparer.Ordinal)];

    // What the rows of the Library show, sort and search: shows as one row, and each season by itself.
    private static List<string> Listed<T>(List<T> titles) where T : TitleInfo, new()
    {
        CleanupItem.Rank(titles);
        return [.. TitleRow.Group(titles).Select(r => (TitleInfo)r.Entry).Concat(titles).Select(t => string.Join("|", TitleRow.NameOf(t), t.FullTitle, t.StableKey, t.Status, t.PlexTitle, t.ArrTitle, t.HasFile, t.IsMonitored, t.IsSeeding,
            t.IsDownloaded, t.TotalSize, t.AddedDate, t.Watched.Best, t.WatchedPercent, t.Watched.LastWatched, t.CleanupRank, Verdict.InList(t), Verdict.MainReason(t), t.SeerRequest?.Id,
            string.Join(",", AppLinks.Torrents([t]).Select(x => x.Name)), string.Join(",", RetentionPolicyService.Keys(t))))];
    }

    private Task<(List<MonitoringItem> Stop, List<MonitoringItem> Start)> LoadNextAsync() => new DashboardInsights(_library.Factory, _library.Health.Object).LoadNextSeasonsAsync();

    private async Task<string> NextSeasonsAsync()
    {
        var (stop, start) = await LoadNextAsync();
        static string Text(MonitoringItem i) => $"{i.Title}|{i.Series?.Id}|{i.When}|{i.Progress}|{i.Reason}|{i.NextAirs}";
        return string.Join("\n", stop.Select(Text).Append("start").Concat(start.Select(Text)));
    }

    /// <returns>The titles as they are now, which are the same as after a full calculation.</returns>
    private async Task<List<string>> CheckAsync()
    {
        var (now, rows, next) = (await NowAsync(), await RowsAsync(), await NextSeasonsAsync());
        await _library.Store.MarkStaleAsync();
        Assert.Equal(await NowAsync(), now);
        Assert.Equal(await NextSeasonsAsync(), next);
        // The same as from the titles themselves.
        var all = await _library.Matching.GetMatchedMediaAsync();
        Assert.Equal(Listed(all), Listed(await _library.Matching.GetLibraryAsync()));
        Assert.Equal(MonitoringItem.ToStop(all, DateTime.UtcNow).Select(i => (i.Title, i.Progress, i.SeasonSize)), (await LoadNextAsync()).Stop.Select(i => (i.Title, i.Progress, i.SeasonSize)));
        Assert.Equal(MonitoringItem.ToStart(all, DateTime.UtcNow).Select(i => (i.Title, i.Reason, i.SeasonSize)), (await LoadNextAsync()).Start.Select(i => (i.Title, i.Reason, i.SeasonSize)));
        Assert.Equal(await RowsAsync(), rows);
        return now;
    }

    [Fact]
    public async Task EveryChoiceGivesTheSameAsCalculatingEverything()
    {
        var policies = _library.Policies;
        var start = await CheckAsync();
        var rows = (await _library.Matching.GetMatchSummaryAsync()).Where(r => r.TotalSize > 0).ToList();
        Assert.Equal(16, rows.Count);
        var (stop, begin) = await LoadNextAsync();
        Assert.Equal(("Running", "Followed"), (Assert.Single(stop).Title, Assert.Single(begin).Title));
        // One title protects another here, or a season waits for its show.
        Assert.Contains(start, t => t.Contains("Leftover download"));

        var random = new Random(3);
        List<Func<Task>> undo = [];
        for (int i = 0; i < 40; i++)
        {
            var row = rows[random.Next(rows.Count)];
            var part = new TitleSummary
            {
                FileName = row.FileName, StableKey = row.StableKey, IsSeasonGroup = row.IsSeasonGroup, SeasonNumber = row.SeasonNumber,
                IsWholeShow = row.IsSeasonGroup && random.Next(2) == 0, IsVersion = row.Title.StartsWith("Twice")
            };
            undo.Add(await policies.ChangeTogetherAsync(async () =>
            {
                if (random.Next(3) == 0) await policies.KeepAsync(part, "test", random.Next(2) == 0 ? DateOnly.FromDateTime(DateTime.Now).AddDays(9) : null);
                else await policies.MarkForDeletionAsync(part);
            }));
            await CheckAsync();
            if (random.Next(3) != 0) continue;
            await undo[^1]();
            undo.RemoveAt(undo.Count - 1);
            await CheckAsync();
        }
        for (int i = undo.Count - 1; i >= 0; i--) await undo[i]();
        Assert.Equal(start, await CheckAsync());
    }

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
            await _library.Policies.MarkForDeletionAsync(await RowAsync(file));
            await CheckAsync();
        }
        await _library.Policies.KeepAsync(await RowAsync("Left.2003.mkv"), null);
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
    public async Task AKeptTitleProtectsTheOtherTitleOfItsTorrent()
    {
        var rows = await _library.Matching.GetMatchSummaryAsync();
        TitleSummary Row(IEnumerable<TitleSummary> all, string file) => all.Single(r => r.FileName == file);
        Assert.True(Row(rows, "Right.2004.mkv").DeletionScore > 0);

        await _library.Policies.KeepAsync(Row(rows, "Left.2003.mkv"), null);
        Assert.Equal("Protected: Shares torrent pack with a protected title", Row(await _library.Matching.GetMatchSummaryAsync(), "Right.2004.mkv").DeletionRule);

        await _library.Policies.UnkeepAsync([Row(rows, "Left.2003.mkv")]);
        Assert.True(Row(await _library.Matching.GetMatchSummaryAsync(), "Right.2004.mkv").DeletionScore > 0);
    }

    private async Task<TitleSummary> RowAsync(string file) => (await _library.Matching.GetMatchSummaryAsync()).Single(r => r.FileName == file);

    private async Task<Dictionary<string, long>> CalculatedAsync()
    {
        using var db = _library.Factory.CreateDbContext();
        return await db.Titles.Select(t => new { t.FileName, t.Score!.Choices }).ToDictionaryAsync(t => t.FileName, t => t.Choices);
    }

    [Fact]
    public async Task AChoiceOnlyCalculatesTheTitlesItCanChange()
    {
        var left = await RowAsync("Left.2003.mkv");
        Assert.All((await CalculatedAsync()).Values, c => Assert.Equal(0, c));

        await _library.Policies.KeepAsync(left, null);
        Assert.True(await _library.Matching.UpdateMatchesAsync());
        Assert.False(await _library.Matching.UpdateMatchesAsync());
        Assert.Equal(["Left.2003.mkv", "Right.2004.mkv"], (await CalculatedAsync()).Where(c => c.Value > 0).Select(c => c.Key).Order());

        // A show has its seasons, and what is listed of it without a file.
        await _library.Policies.SkipNextSeasonsAsync(new SonarrSeriesRecord { TvdbId = 12, Title = "Running" }, null);
        await _library.Matching.UpdateMatchesAsync();
        Assert.All((await CalculatedAsync()).Where(c => c.Value == 2), c => Assert.StartsWith("Running", c.Key));
        Assert.Equal(2, (await CalculatedAsync()).Values.Max());
    }

    [Fact]
    public async Task DeletingOnlyLoadsTheTitleAndWhatSharesItsTorrent()
    {
        await _library.Policies.MarkForDeletionAsync(await RowAsync("Left.2003.mkv"));

        var group = await _library.Matching.GetGroupsAsync(["TMDB:3"]);

        Assert.Equal([("Left.2003.mkv", RetentionPolicyType.Delete), ("Right.2004.mkv", RetentionPolicyType.Standard)], group.Select(e => (e.FileName, e.RetentionPolicy)));
        Assert.All(group, e => Assert.Equal("Pack", e.Torrent?.Name));
        Assert.Empty(await _library.Matching.GetGroupsAsync(["tmdb:404"]));
        // A sync can change what belongs together, so that is found out first.
        await _library.Store.MarkStaleAsync();
        Assert.Equal(2, (await _library.Matching.GetGroupsAsync(["tmdb:3"])).Count);
        Assert.False((await _library.Store.GetStateAsync()).AreLinksStale);
    }

    [Fact]
    public async Task AChoiceMadeDuringACalculationIsNotForgotten()
    {
        var left = await RowAsync("Left.2003.mkv");
        // As when it is made while everything is calculated, and the app stops right after.
        var (before, entries) = (await _library.Store.GetStateAsync(), await _library.Matching.GetMatchedMediaAsync());
        await _library.Policies.KeepAsync(left, null);
        await _library.Store.SaveAsync(entries, before);
        _library.Restart();
        Assert.Equal("Protected: Keep forever", (await RowAsync("Left.2003.mkv")).DeletionRule);
        await CheckAsync();

        // The same for one that is made while the scores of its group are calculated.
        (before, entries) = (await _library.Store.GetStateAsync(), await _library.Matching.GetGroupsAsync(["tmdb:3"]));
        await _library.Policies.UnkeepAsync([left]);
        await _library.Store.SaveScoresAsync(entries, before, all: false);
        _library.Restart();
        Assert.True((await RowAsync("Left.2003.mkv")).DeletionScore > 0);
        await CheckAsync();
    }

    [Fact]
    public async Task AChoiceThatCannotBeSavedChangesNothing()
    {
        await _library.Matching.UpdateMatchesAsync();
        using var db = _library.Factory.CreateDbContext();
        db.RetentionPolicies.AddRange(new RetentionPolicyRecord { StableKey = "tmdb:1", MediaType = "movie", Title = "Alone" }, new RetentionPolicyRecord { StableKey = "tmdb:1", MediaType = "movie", Title = "Alone" });

        await Assert.ThrowsAsync<DbUpdateException>(() => _library.Store.SaveChoiceAsync(db, ["tmdb:1"]));

        Assert.Equal(0, (await _library.Store.GetStateAsync()).Choices);
        Assert.False(await _library.Matching.UpdateMatchesAsync());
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
        await _library.Policies.KeepAsync(await RowAsync("Alone.2001.mkv"), null, DateOnly.FromDateTime(DateTime.Now));
        Assert.StartsWith("Protected: Keep until", (await RowAsync("Alone.2001.mkv")).DeletionRule);
        using (var db = _library.Factory.CreateDbContext())
        {
            await db.RetentionPolicies.ExecuteUpdateAsync(set => set.SetProperty(p => p.KeepUntilDate, DateOnly.FromDateTime(DateTime.Now).AddDays(-1)));
            await db.AppConfigs.ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesScoresKey, "yesterday"));
        }
        Assert.True((await RowAsync("Alone.2001.mkv")).DeletionScore > 0);
        await CheckAsync();
    }

    [Fact]
    public async Task CleanupsAreTheSameWhenOnlyTheGroupIsCalculated()
    {
        async Task<List<string>> CleanupsAsync()
        {
            using var db = _library.Factory.CreateDbContext();
            return [.. (await db.CleanupRecords.ToListAsync()).Select(r => $"{r.StableKey}|{r.Season}|{r.FileName}|{r.Title}|{r.Reason}|{r.Files}|{r.GoneAt != null}|{r.FreedAt != null}").Order(StringComparer.Ordinal)];
        }
        async Task CheckCleanupsAsync(int count)
        {
            await _library.Matching.UpdateMatchesAsync();
            var now = await CleanupsAsync();
            Assert.Equal(count, now.Count);
            await _library.Store.MarkStaleAsync();
            await _library.Matching.UpdateMatchesAsync();
            Assert.Equal(await CleanupsAsync(), now);
        }
        // Another movie is the same file on the disk under another name, without a torrent in common.
        using (var db = _library.Factory.CreateDbContext())
        {
            var file = db.FileRecords.Single(f => f.FilePath.EndsWith("Twice.2002.2160p.mkv"));
            file.HardlinkCount = 2;
            db.FileRecords.Add(new() { FilePath = "/data/movies/Again/Again.2001.mkv", Size = file.Size, Allocated = file.Allocated, Identity = file.Identity, HardlinkCount = 2 });
            db.PlexMovieRecords.Add(new() { PlexKey = "m9", Title = "Again", Year = 2001, TmdbId = 99, LibraryKey = "1", AddedAt = DateTime.UtcNow.AddYears(-2), MediaFiles = [new() { FilePath = "/data/movies/Again/Again.2001.mkv", Size = file.Size }] });
            db.SaveChanges();
        }
        await _library.Store.MarkStaleAsync();
        var rows = await _library.Matching.GetMatchSummaryAsync();
        var (one, again) = (rows.Single(r => r.StableKey == "tmdb:2" && r.FileName.Contains("2160p")), rows.Single(r => r.StableKey == "tmdb:99"));
        one.IsVersion = true;
        var ended = rows.Where(r => r.StableKey == "tvdb:11").ToList();
        Assert.Equal(3, ended.Count);

        await _library.Policies.MarkForDeletionAsync(one);
        await CheckCleanupsAsync(1);
        // The file counts once.
        await _library.Policies.MarkForDeletionAsync(again);
        await CheckCleanupsAsync(1);
        // Still marked by the other one.
        await _library.Policies.UnmarkAsync([one]);
        await CheckCleanupsAsync(1);
        foreach (var season in ended) await _library.Policies.MarkForDeletionAsync(season);
        await CheckCleanupsAsync(4);
        await _library.Policies.UnmarkAsync([again]);
        await CheckCleanupsAsync(3);
        await _library.Policies.UnmarkAsync(ended);
        await CheckCleanupsAsync(0);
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
    [Fact]
    public async Task ARowOfTheLibraryOpensWithItsFiles()
    {
        var list = await _library.Matching.GetLibraryAsync();
        foreach (var row in TitleRow.Group(list))
        {
            var files = await _library.Matching.GetGroupsAsync([row.Entry.StableKey]);
            var open = OpenTitle.Find(files, row.Entry.StableKey, [.. row.Parts.Select(p => p.FileName)], joined: true)!;
            Assert.Equal(TitleRow.NameOf(row.Entry), TitleRow.NameOf(open.Entry));
            Assert.Equal(row.Parts.Select(p => p.FileName), open.Rows.Select(p => p.FileName));
            var one = OpenTitle.Find(files, row.Entry.StableKey, [row.Parts[^1].FileName], joined: false)!;
            Assert.Equal((row.Parts[^1].FileName, 1), (one.Entry.FileName, one.Rows.Count));
            // All of the show or movie, also for one part of it.
            Assert.Equal(open.Show.Select(p => p.FileName), one.Show.Select(p => p.FileName));
        }

        // A choice can split a row while it is open.
        var show = TitleRow.Group(list).First(r => r.Parts.Count > 1 && RetentionPolicyService.IsShowKey(r.Entry.StableKey));
        await _library.Policies.MarkForDeletionAsync((await _library.Matching.GetGroupsAsync([show.Entry.StableKey])).First(t => t.FileName == show.Parts[0].FileName));
        var rest = OpenTitle.Find(await _library.Matching.GetGroupsAsync([show.Entry.StableKey]), show.Entry.StableKey, [.. show.Parts.Skip(1).Select(p => p.FileName)], joined: true)!;
        Assert.Equal(show.Parts.Skip(1).Select(p => p.FileName), rest.Rows.Select(p => p.FileName));
        Assert.Null(OpenTitle.Find([], "tmdb:404", ["gone.mkv"], joined: true));
    }

    [Fact]
    public async Task ARowOpensWithTheScoresOfTheListItIsIn()
    {
        var row = (await _library.Matching.GetLibraryAsync()).Single(t => t.StableKey == "tmdb:1" && t.PlexMovie != null);
        _library.SetHealth(SourceHealthState.Failed);
        Assert.Equal(row.DeletionRule, (await _library.Matching.LoadTitlesAsync(["tmdb:1"])).Single(t => t.FileName == row.FileName).DeletionRule);
        Assert.True((await _library.Matching.GetGroupsAsync(["tmdb:1"])).Single(t => t.FileName == row.FileName).IsDeletionPausedDueToStaleSync);
    }

    [Fact]
    public async Task WhereToDeleteFollowsAChoiceMadeWhileTheDialogIsOpen()
    {
        // Two movies share a torrent. Keeping one also keeps the torrent.
        var links = new AppLinkService(_library.Factory);
        async Task<List<DeletePlace>> FindAsync() => await links.WhereToDeleteAsync("tmdb:3", new HashSet<string> { "Left.2003.mkv" }, false, await _library.Matching.GetGroupsAsync(["tmdb:3"]));
        var titles = await _library.Matching.GetGroupsAsync(["tmdb:3"]);
        foreach (var title in titles) await _library.Policies.MarkForDeletionAsync(title);
        var seen = await FindAsync();
        Assert.True(seen.Single(p => p.App == "qBittorrent").IsSuggested);
        Assert.True(TitleDeletion.IsCurrent(seen, await FindAsync(), false));
        await _library.Policies.SetPolicyAsync(titles.Single(t => t.StableKey == "tmdb:4"), RetentionPolicyType.KeepForever);
        var now = await FindAsync();
        Assert.False(now.Single(p => p.App == "qBittorrent").IsSuggested);
        Assert.False(TitleDeletion.IsCurrent(seen, now, false));
        // Without the torrent it can still go.
        Assert.True(TitleDeletion.IsCurrent(seen.Where(p => p.App == "Radarr"), now, false));

        await _library.Policies.SetPolicyAsync(titles.Single(t => t.StableKey == "tmdb:3"), RetentionPolicyType.KeepForever);
        Assert.Empty(await FindAsync());
    }
}
