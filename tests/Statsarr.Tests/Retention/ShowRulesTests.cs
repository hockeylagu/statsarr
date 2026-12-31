using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;
using static Statsarr.Tests.Retention.RuleSamples;

namespace Statsarr.Tests.Retention;

/// <summary>What is suggested for a show depends on all of its seasons.</summary>
public class ShowRulesTests
{
    [Fact]
    public async Task ActiveSeasonProgression_ProtectsSeason_AndFinishedSeasonAdds10()
    {
        var service = CreateService();

        var ep1 = new MatchedMediaEntry { FileName = "S01E01.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "e1" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        var ep2 = new MatchedMediaEntry { FileName = "S01E02.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "e2" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        ep1.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "e1", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-70), Duration = 2500, PercentComplete = 100 });

        var progressingSeason = new MatchedMediaEntry
        {
            FileName = "Show - Season 01",
            IsSeasonGroup = true,
            EpisodeCount = 2,
            SonarrSeries = new SonarrSeriesRecord { Id = 1, Title = "Show", Monitored = false },
            GroupedEntries = new List<MatchedMediaEntry> { ep1, ep2 }
        };

        var doneEp1 = new MatchedMediaEntry { FileName = "S02E01.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "d1" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        var doneEp2 = new MatchedMediaEntry { FileName = "S02E02.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "d2" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        doneEp1.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "d1", User = "Bob", WatchedAt = DateTime.UtcNow.AddDays(-400), Duration = 2500, PercentComplete = 100 });
        doneEp2.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "d2", User = "Bob", WatchedAt = DateTime.UtcNow.AddDays(-365), Duration = 2500, PercentComplete = 100 });

        var finishedSeason = new MatchedMediaEntry
        {
            FileName = "Show - Season 02",
            IsSeasonGroup = true,
            EpisodeCount = 2,
            SonarrSeries = new SonarrSeriesRecord { Id = 1, Title = "Show", Monitored = false },
            GroupedEntries = new List<MatchedMediaEntry> { doneEp1, doneEp2 }
        };

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { progressingSeason, finishedSeason });

        // Alice watched E01 70d ago (< 90d progression window) and hasn't watched E02 -> protected!
        Assert.Equal(DeletionPriority.None, progressingSeason.DeletionLevel);
        Assert.Contains("progressing through season", progressingSeason.DeletionRule);

        // Bob finished both episodes 365d ago: 30 (age) + 10 (unmonitored) + 10 (season finished) = 50 (Normal)
        Assert.Equal(50, finishedSeason.DeletionScore);
        Assert.Equal(DeletionPriority.Normal, finishedSeason.DeletionLevel);
        Assert.Contains(finishedSeason.DeletionReasons, r => r.Code == "SEASON_FINISHED");
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(200, false)]
    public async Task LaterSeasonsAreProtectedWhileAShowIsInProgress(int daysAgo, bool isProtected)
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        var third = CreateSeason(3);
        first.GroupedEntries.ForEach(e => Watch(e, "Alice", 900));
        second.GroupedEntries.ForEach(e => Watch(e, "Alice", daysAgo));

        await CreateService().PopulateDeletionPrioritiesAsync([first, second, third]);

        Assert.Equal(isProtected, third.DeletionRule.StartsWith("Protected: Earlier part of the show"));
        Assert.Equal(!isProtected, first.DeletionScore > 0); // The show goes as a whole, or waits.
        Assert.Equal(third.DeletionScore, first.DeletionScore);
    }

    [Fact]
    public async Task AShowWaitsUntilNoSeasonIsSeeding()
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        first.GroupedEntries[0].Torrent = new TorrentRecord { Hash = "h1", State = "stalledUP" };

        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);
        Assert.Equal(DeletionRuleService.SeedingRule, first.DeletionRule);
        Assert.Equal("Waiting for the rest of the show: Actively seeding", second.DeletionRule);
        Assert.Equal(0, second.DeletionScore);

        first.GroupedEntries[0].Torrent!.State = "stoppedUP";
        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);
        Assert.True(first.DeletionScore > 0);
        Assert.Equal(first.DeletionScore, second.DeletionScore);
    }

    [Theory]
    [InlineData(1, 391, true)]   // Tried once, long ago
    [InlineData(1, 300, false)]  // Not long enough ago
    [InlineData(4, 391, true)]   // Below a quarter of the show
    [InlineData(5, 391, false)]  // Watched more than a try
    public async Task AFewEpisodesTriedLongAgoCountAsUnwatched(int watched, int daysAgo, bool abandoned)
    {
        var seasons = Enumerable.Range(1, 10).Select(CreateSeason).ToList(); // 20 episodes
        foreach (var episode in seasons.SelectMany(s => s.GroupedEntries).Take(watched)) Watch(episode, "Alice", daysAgo);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Equal(abandoned, s.DeletionReasons.Any(r => r.Description.StartsWith($"{watched} of 20 episodes watched, last played "))));
        // Below a quarter it was dropped, not watched, however long ago.
        Assert.All(seasons, s => Assert.Equal(watched == 5, s.DeletionReasons.Any(r => r.Code == "AGE_INACTIVE")));
    }

    [Theory]
    [InlineData("continuing", RetentionPolicyType.Standard, false)]
    [InlineData("upcoming", RetentionPolicyType.Standard, false)]
    [InlineData("ended", RetentionPolicyType.Standard, true)]
    // Not synced since the update.
    [InlineData(null, RetentionPolicyType.Standard, true)]
    [InlineData("continuing", RetentionPolicyType.Delete, true)]
    public async Task AContinuingShowIsOnlySuggestedWhenMarkedByHand(string? status, RetentionPolicyType policy, bool suggested)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var season = CreateSeason(1);
        // Only the episodes know their series.
        foreach (var episode in season.GroupedEntries)
            episode.SonarrEpisode = new() { Series = new() { Title = "Show", Status = status, Monitored = true } };
        // Someone finished it, so the next season is worth waiting for.
        season.GroupedEntries.ForEach(e => Watch(e, "Alice", 900));
        if (policy != RetentionPolicyType.Standard) await policies.SetPolicyAsync(season, policy);

        await CreateService(retentionPolicyService: policies).PopulateDeletionPrioritiesAsync([season]);

        Assert.Equal(suggested, season.DeletionScore > 0);
        Assert.Equal(!suggested, season.DeletionRule == "Protected: Show is still continuing");
    }

    [Theory]
    // The latest season decides, whatever happened to the earlier ones.
    [InlineData(3, 1000, true)]
    [InlineData(2, 1000, false)]
    // It only arrived now, so the season before decides until people had time to watch it.
    [InlineData(2, 10, true)]
    [InlineData(1, 10, false)]
    public async Task AShowIsFollowedWhenSomeoneFinishedItsLatestSeason(int finished, int arrivedDaysAgo, bool followed)
    {
        List<MatchedMediaEntry> Show(bool monitorsNext)
        {
            var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
            foreach (var season in seasons) season.SonarrSeries = new() { Title = "Show", Status = "continuing", Monitored = monitorsNext, MonitorsNext = monitorsNext, MonitorsNewSeasons = true };
            foreach (var episode in seasons[2].GroupedEntries.Append(seasons[2])) episode.PlexEpisode!.AddedAt = DateTime.UtcNow.AddDays(-arrivedDaysAgo);
            foreach (var episode in seasons.Take(finished).SelectMany(s => s.GroupedEntries)) Watch(episode, "Alice", 200);
            return seasons;
        }

        var monitored = Show(true);
        await CreateService().PopulateDeletionPrioritiesAsync(monitored);
        Assert.All(monitored, s => Assert.Equal(!followed, s.ShouldUnmonitor));
        Assert.Empty(MonitoringItem.ToStart(monitored, DateTime.UtcNow));

        var stopped = Show(false);
        await CreateService().PopulateDeletionPrioritiesAsync(stopped);
        Assert.All(stopped, s => Assert.False(s.ShouldUnmonitor));
        var start = MonitoringItem.ToStart(stopped, DateTime.UtcNow);
        if (followed) Assert.Equal("Monitor next seasons", NextSeason.For(stopped, DateTime.UtcNow)!.Answer);
        else Assert.Empty(start);
    }

    [Theory]
    [InlineData("ended", 3, false)]
    [InlineData("continuing", 3, true)]
    [InlineData("continuing", 2, false)]
    public async Task AnUnmonitoredShowThatReturnsIsMonitoredAgainWhenItWasWatched(string status, int finished, bool suggested)
    {
        var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
        // As it is left after the show was unmonitored when it ended.
        foreach (var season in seasons) season.SonarrSeries = new() { Title = "Show", Status = status, Monitored = false, MonitorsNext = false, MonitorsNewSeasons = false };
        foreach (var episode in seasons[2].GroupedEntries.Append(seasons[2])) episode.PlexEpisode!.AddedAt = DateTime.UtcNow.AddDays(-1000);
        foreach (var episode in seasons.Take(finished).SelectMany(s => s.GroupedEntries)) Watch(episode, "Alice", 700);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.Equal(suggested ? "Monitor next seasons" : null, NextSeason.For(seasons, DateTime.UtcNow)?.Answer);
    }

    [Theory]
    [InlineData(false, "", false)]
    [InlineData(true, "", true)]
    [InlineData(false, "5", true)]
    // Another Sonarr that would download the next season still counts.
    [InlineData(false, "", true, true)]
    public async Task AShowWithOnlyAnAiringSeasonLeftHasNothingToStop(bool monitorsNew, string empty, bool listed, bool second = false)
    {
        SonarrSeriesRecord Series(bool later, string waiting) => new() { Title = "Show", Status = "continuing", Monitored = true, MonitorsNext = true, MonitorsNewSeasons = later, AiringSeasons = "3", EmptySeasons = waiting };
        var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
        foreach (var season in seasons) season.SonarrSeries = Series(monitorsNew, empty);
        if (second) seasons[1].SonarrSeries = Series(true, "");
        Watch(seasons[0].GroupedEntries[0], "Alice", 200);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Equal(listed, s.ShouldUnmonitor));
        // It still gets episodes, so it is not suggested for deletion either.
        Assert.All(seasons, s => Assert.Equal((0, listed ? DeletionRuleService.UnmonitorRule : "Protected: Show is still continuing"), (s.DeletionScore, s.DeletionRule)));
        var item = MonitoringItem.ToStop(seasons, DateTime.UtcNow).SingleOrDefault();
        Assert.Equal((listed, listed), (item != null, item?.Series?.CanUnmonitorNext == true));
    }

    [Fact]
    public async Task TheShowThatAirsFirstIsStoppedFirst()
    {
        var all = new List<MatchedMediaEntry>();
        foreach (var (id, empty, size) in new[] { (1, "", 900), (2, "4", 10), (3, "4", 20), (4, "4", 5), (5, "", 1000), (6, "2", 15) })
        {
            var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
            foreach (var season in seasons)
            {
                foreach (var part in season.GroupedEntries) part.PlexEpisodeFile!.Size = size;
                season.SonarrSeries = new() { Id = id, TvdbId = 100 + id, Title = $"Show {id}", Status = "continuing", Monitored = true, MonitorsNext = true, MonitorsNewSeasons = true, EmptySeasons = empty };
                foreach (var part in season.GroupedEntries.Append(season)) if (part.PlexEpisode != null) part.PlexEpisode.ShowPlexKey = $"show{id}";
            }
            Watch(seasons[0].GroupedEntries[0], "Alice", 200);
            await CreateService().PopulateDeletionPrioritiesAsync(seasons);
            all.AddRange(seasons);
        }

        var now = DateTime.UtcNow;
        var items = MonitoringItem.ToStop(all, now, new Dictionary<int, DateTime> { [2] = now.AddDays(48.5), [4] = now.AddDays(3.5), [6] = now.AddDays(-900) });
        // By date to come, then those that wait for a season without one, then by size.
        Assert.Equal(["Show 4", "Show 2", "Show 3", "Show 6", "Show 5", "Show 1"], items.Select(i => i.Title));
        Assert.Equal($"airs in 3 days · {Statsarr.Helpers.FormattingHelper.FormatSize(10)} per season", items[0].When);
        Assert.StartsWith("played ", items[2].When);
        Assert.EndsWith($" ago · {Statsarr.Helpers.FormattingHelper.FormatSize(40)} per season", items[2].When);
    }

    [Fact]
    public async Task OnlyASeasonThatSonarrWaitsForHasADateToStopIt()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        var (now, later) = (DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(40));
        using (var db = factory.CreateDbContext())
        {
            db.SonarrInstances.Add(new() { Id = 1, Name = "TV" });
            db.SonarrSeriesRecords.AddRange(
                new() { Id = 1, SonarrInstanceId = 1, SonarrSeriesId = 1, Title = "Waits", Monitored = true, EmptySeasons = "2,5,6", AiringSeasons = "4" },
                new() { Id = 2, SonarrInstanceId = 1, SonarrSeriesId = 2, Title = "No date", Monitored = true, EmptySeasons = "2" },
                new() { Id = 3, SonarrInstanceId = 1, SonarrSeriesId = 3, Title = "Off", Monitored = false, EmptySeasons = "2" },
                new() { Id = 4, SonarrInstanceId = 1, SonarrSeriesId = 4, Title = "Only old", Monitored = true, EmptySeasons = "1,2" });
            void Add(int show, int season, int number, DateTime? airs) => db.SonarrEpisodeRecords.Add(new() { SonarrEpisodeId = show * 100 + season * 10 + number, SonarrSeriesRecordId = show, SeasonNumber = season, EpisodeNumber = number, AirDateUtc = airs });
            Add(1, 2, 1, now.AddDays(-1500));
            Add(1, 4, 9, now.AddDays(1));
            Add(1, 5, 1, later);
            Add(1, 5, 2, later.AddDays(7));
            Add(1, 6, 1, null);
            Add(2, 2, 1, null);
            Add(3, 2, 1, later);
            Add(4, 1, 1, now.AddDays(-900));
            Add(4, 2, 1, now.AddDays(-500));
            db.SaveChanges();
        }
        var airs = await new DashboardInsights(factory, null!).LoadNextAiringAsync();
        // An old season that was never found does not hide the one to come.
        Assert.Equal([(1, later), (4, now.AddDays(-500))], airs.OrderBy(a => a.Key).Select(a => (a.Key, a.Value)));
    }

    [Theory]
    // Played in the last 30 days, in the last 90 days, dropped, and never played.
    [InlineData(20, true, false, "Protected: Show is still continuing")]
    [InlineData(80, true, true, "Protected: Show is still continuing")]
    [InlineData(200, true, true, DeletionRuleService.UnmonitorRule)]
    [InlineData(200, false, false, null)]
    [InlineData(0, true, true, DeletionRuleService.UnmonitorRule)]
    [InlineData(0, false, false, null)]
    public async Task AContinuingShowNobodyWatchesIsUnmonitoredBeforeItIsSuggested(int daysAgo, bool monitorsNext, bool unmonitor, string? rule)
    {
        var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
        foreach (var season in seasons) season.SonarrSeries = new() { Title = "Show", Status = "continuing", Monitored = true, MonitorsNext = monitorsNext };
        if (daysAgo > 0) Watch(seasons[0].GroupedEntries[0], "Alice", daysAgo);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Equal(unmonitor, s.ShouldUnmonitor));
        Assert.All(seasons, s => Assert.Equal(daysAgo == 200, s.IsDropped));
        var items = MonitoringItem.ToStop(seasons, DateTime.UtcNow);
        if (!unmonitor) Assert.Empty(items);
        else
        {
            var item = Assert.Single(items); // One line for the whole show.
            Assert.Equal(("Show", seasons.Sum(s => s.TotalSize) / 3), (item.Title, item.SeasonSize));
            Assert.Equal("S03 · 0/2 watched", item.Progress);
            Assert.EndsWith(daysAgo == 0 ? "never played" : " ago", item.LastPlayed);
            Assert.StartsWith(daysAgo == 0 ? "Season 3: 0 of 2 watched · never played" : "Season 3: 0 of 2 watched · show last played ", item.Reason);
        }
        if (rule != null) Assert.All(seasons, s => Assert.Equal(rule, s.DeletionRule));
        else Assert.All(seasons, s => Assert.DoesNotContain("continuing", s.DeletionRule));
    }

    [Fact]
    public void WatchHistoryListsEveryPlayByPersonAndSeason()
    {
        var seasons = Enumerable.Range(1, 2).Select(CreateSeason).ToList(); // 2 episodes each
        foreach (var episode in seasons.SelectMany(s => s.GroupedEntries)) Watch(episode, "Bob", 300);
        Watch(seasons[0].GroupedEntries[0], "Alice", 200);
        Watch(seasons[0].GroupedEntries[0], "Alice", 20); // Again.
        Watch(seasons[1].GroupedEntries[1], "alice", 100);
        seasons[1].GroupedEntries[1].TautulliHistory[^1].PercentComplete = 12;

        var people = WatchHistory.For(seasons);

        // The last one who played comes first, and so does the season they played last.
        Assert.Equal(["Alice", "Bob"], people.Select(p => p.Viewer.User));
        Assert.Equal([(1, 1, 2, 2), (2, 0, 2, 1)], people[0].Seasons.Select(s => (s.Season!.Value, s.Completed, s.Total, s.Plays.Count)));
        Assert.True(people[0].Seasons[0].First < people[0].Seasons[0].Last);
        Assert.Equal((2, 12, false), (people[0].Seasons[1].Plays[0].Episode!.Value, people[0].Seasons[1].Plays[0].Percent, people[0].Seasons[1].Plays[0].IsFinished));

        var movie = new MatchedMediaEntry { PlexMovie = new() { PlexKey = "1" }, TautulliHistory = [new() { PlexKey = "1", User = "Alice", PercentComplete = 95 }] };
        var only = Assert.Single(Assert.Single(WatchHistory.For([movie])).Seasons);
        Assert.Equal((null, 1, 1), (only.Season, only.Completed, only.Total));
        Assert.Null(WatchHistory.For([movie])[0].Summary);
        movie.TautulliHistory.Add(new() { PlexKey = "1", User = "Alice", PercentComplete = 90, WatchedAt = DateTime.UtcNow });
        Assert.Equal(("2 times", 90), (WatchHistory.For([movie])[0].Summary, WatchHistory.For([movie])[0].Seasons[0].Plays[0].Percent));
        Assert.Equal("Watched 2 times", movie.Watched.Best!.TextWithRepeats);
        Assert.Equal(("1 of 4 · 1 rewatched", people[0].Seasons[0].First), (people[0].Viewer.TextWithRepeats, people[0].Viewer.FirstWatched));
        Assert.StartsWith("1 of 2 · ", people[0].Seasons[0].Summary);
        Assert.Equal("1 of 4", people[0].Summary); // The one they watched twice counts once.
        Assert.Empty(WatchHistory.For([new()]));
    }

    [Theory]
    [InlineData(true, "MONITORED")]
    [InlineData(false, "UNMONITORED")]
    public async Task AShowIsMonitoredOnlyWhenTheSeriesIs(bool series, string code)
    {
        var season = CreateSeason(1);
        season.SonarrSeries = new() { Title = "Show", Monitored = series };
        foreach (var episode in season.GroupedEntries)
        {
            episode.SonarrSeries = season.SonarrSeries;
            episode.SonarrEpisode = new() { Monitored = true, Series = season.SonarrSeries };
        }

        await CreateService().PopulateDeletionPrioritiesAsync([season]);

        Assert.Contains(season.DeletionReasons, r => r.Code == code);
    }

    [Fact]
    public async Task ASeedingShowIsScoredAsAWhole()
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        first.GroupedEntries[0].Torrent = new() { Hash = "h1", State = "stalledUP" };

        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);

        Assert.NotEmpty(first.DeletionReasons);
        Assert.Equal(first.DeletionReasons, second.DeletionReasons);
        Assert.All(new[] { first, second }, s => Assert.Equal((0, DeletionPriority.None), (s.DeletionScore, s.DeletionLevel)));
        Assert.Equal(first.ShownScore, Assert.Single(TitleRow.Group([first, second])).Entry.ShownScore);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]   // One season still seeds
    [InlineData(false, false)] // Only the first season is marked
    public async Task AMarkedShowKeepsTheScoreOfTheWholeShow(bool wholeShow, bool seeds)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var seasons = Enumerable.Range(1, 10).Select(CreateSeason).ToList(); // 20 episodes
        Watch(seasons[0].GroupedEntries[0], "Alice", 391);
        if (seeds) seasons[0].GroupedEntries[0].Torrent = new() { Hash = "h1", State = "stalledUP" };
        var service = CreateService(retentionPolicyService: policies);

        await service.PopulateDeletionPrioritiesAsync(seasons);
        var before = Assert.Single(TitleRow.Group(seasons)).Entry;
        Assert.Contains(before.DeletionReasons, r => r.Description.StartsWith("1 of 20 episodes watched"));

        foreach (var row in Decisions.MarkRows(wholeShow ? before : seasons[0], wholeShow ? seasons : [seasons[0]], onlyThis: !wholeShow)) await policies.MarkForDeletionAsync([row]);
        await service.PopulateDeletionPrioritiesAsync(seasons);

        var rows = TitleRow.Group(seasons);
        Assert.Equal(wholeShow ? 1 : 2, rows.Count);
        var marked = Assert.Single(rows, r => r.Entry.RetentionPolicy == RetentionPolicyType.Delete).Entry;
        Assert.Equal(wholeShow, marked.DeletionReasons.Any(r => r.Description.StartsWith("1 of 20 episodes watched")));
        if (wholeShow) Assert.Equal((before.ShownScore, before.DeletionScore), (marked.ShownScore, marked.DeletionScore));
    }

    [Fact]
    public async Task AShowDroppedPartwayScoresAsUnwatched()
    {
        var seasons = Enumerable.Range(1, 10).Select(CreateSeason).ToList();
        Watch(seasons[0].GroupedEntries[0], "Alice", 200);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Contains(s.DeletionReasons, r => r is { Code: "AGE_UNWATCHED", Description: "Tried, then dropped 6 months ago", ScoreDelta: 27 }));
    }

    [Fact]
    public async Task ASeasonTheViewerFinishedAfterwardsIsNotNext()
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        first.GroupedEntries.ForEach(e => Watch(e, "Alice", 150));
        second.GroupedEntries.ForEach(e => Watch(e, "Alice", 120));

        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);

        Assert.DoesNotContain("Protected", second.DeletionRule);
    }

    [Fact]
    public async Task ASingleEpisodeAfterTheLastWatchedOneIsProtected()
    {
        var watched = CreateEpisode(1, 3);
        Watch(watched, "Alice", 100);
        var next = CreateEpisode(1, 4);
        var previous = CreateEpisode(1, 2);

        await CreateService().PopulateDeletionPrioritiesAsync([watched, next, previous]);

        Assert.StartsWith("Protected: Earlier part of the show", next.DeletionRule);
        Assert.DoesNotContain("Protected", previous.DeletionRule);
    }

    [Fact]
    public async Task OneEpisodeCannotCompleteSeasonOrRequest()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);

        var first = new MatchedMediaEntry { PlexEpisode = new() { PlexKey = "1", ShowPlexKey = "s" }, PlexEpisodeFile = new() { Size = 100 } };
        first.TautulliHistory.Add(new() { PlexKey = "1", User = "viewer", PercentComplete = 100, WatchedAt = DateTime.UtcNow.AddYears(-1) });
        var second = new MatchedMediaEntry { PlexEpisode = new() { PlexKey = "2", ShowPlexKey = "s" }, PlexEpisodeFile = new() { Size = 100 } };
        var season = new MatchedMediaEntry
        {
            IsSeasonGroup = true,
            EpisodeCount = 2,
            GroupedEntries = [first, second],
            PlexEpisode = first.PlexEpisode,
            SeerRequest = new() { RequestedByUsername = "viewer", CreatedAt = DateTime.UtcNow.AddYears(-2) }
        };

        await policies.SetPolicyAsync(season, RetentionPolicyType.Disposable);
        await CreateService(retentionPolicyService: policies).PopulateDeletionPrioritiesAsync([season]);

        Assert.DoesNotContain(season.DeletionReasons, r => r.Code.Contains("DISPOSABLE") || r.Code is "REQUESTER_COMPLETED" or "SEASON_FINISHED");
    }
}
