using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public record Usage(int Added, int FirstWatched, int NewWatched, int Watched, int Known, int Unknown);
public record Activity(Usage Movies, Usage Episodes, Requests? Requests, bool CanMeasure, bool PlexCurrent, List<MissingFile> Missing, List<RemovedTitle> Removed, List<GoneFile> Gone, List<WaitingRequest> Waiting, List<Replacement> Replaced);
public record ActivitySnapshot(List<LibraryItem> Movies, List<LibraryItem> Episodes, ILookup<string, TautulliHistoryRecord> Plays, IReadOnlyDictionary<int, Requests>? Requests, bool CanMeasure, bool PlexCurrent, DateTime LoadedAtUtc, List<MissingFile> Missing, List<RemovedTitle> Removed, List<GoneFile> Gone, List<WaitingRequest> Waiting, List<Replacement> Replaced);
public record ActivityTitle(string Title, int Items, int Viewers, DateTime Latest, string? Key = null);
public record ActivityViewer(string User, int Plays, TimeSpan Time);
public record ActivityDetails(List<ActivityTitle> Added, List<ActivityTitle> Watched, List<ActivityViewer> Viewers, List<ActivityRequest> Requests);
/// <summary>A movie or an episode. Episodes carry the title of their show, so they are listed as one row per show.</summary>
public record NamedItem(string Key, string Title, DateTime Added, bool IsEpisode, string? TitleKey = null);
public record LibraryCounts(int MovieCount, int ShowCount, List<MediaFile> Files);

/// <summary>What was added and watched, and by whom.</summary>
public class DashboardInsights(IDbContextFactory<AppDbContext> factory, IServiceHealthService health, MissingFiles missing, RequestInsights requests)
{
    public static readonly int[] Periods = [7, 30, 90, 365];

    /// <summary>The first play that Tautulli knows. Nothing is known about earlier ones.</summary>
    public async Task<DateTime?> LoadHistoryStartAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        return await db.TautulliHistoryRecords.MinAsync(h => (DateTime?)h.WatchedAt);
    }

    public async Task<ActivitySnapshot> LoadSnapshotAsync(ServiceHealthSummary? preloadedHealth = null)
    {
        var now = DateTime.UtcNow;
        var sources = (preloadedHealth ?? await health.GetHealthSummaryAsync()).Items;
        bool Current(string name) => sources.Any(i => i.Name == name && i.State == SourceHealthState.Healthy);
        var canMeasure = Current("Tautulli") && Current("Plex");
        var seerCurrent = Current("Seer");

        var missingTask = Task.Run(missing.LoadMissingAsync);
        var removedTask = Task.Run(missing.LoadRemovedAsync);
        var goneTask = Task.Run(missing.LoadGoneAsync);
        var waitingTask = Task.Run(requests.LoadWaitingAsync);
        var replacedTask = Task.Run(async () =>
        {
            using var db = await factory.CreateDbContextAsync();
            return await Replacement.LoadAsync(db, now.AddDays(-Periods[^1]));
        });
        var moviesTask = Task.Run(async () =>
        {
            using var db = await factory.CreateDbContextAsync();
            return await db.PlexMovieRecords.AsNoTracking()
                .Select(m => new LibraryItem(m.PlexKey, m.AddedAt, m.TmdbId, null, 0, 0))
                .ToListAsync();
        });

        var episodesTask = Task.Run(async () =>
        {
            using var db = await factory.CreateDbContextAsync();
            return await (from e in db.PlexEpisodeRecords.AsNoTracking()
                join show in db.PlexShowRecords.AsNoTracking() on e.ShowPlexKey equals show.PlexKey into shows
                from show in shows.DefaultIfEmpty()
                select new LibraryItem(e.PlexKey, e.AddedAt, null, show == null ? null : show.TvdbId, e.SeasonNumber, e.EpisodeNumber)).ToListAsync();
        });

        var historyTask = canMeasure
            ? Task.Run(async () =>
            {
                using var db = await factory.CreateDbContextAsync();
                return await db.TautulliHistoryRecords.AsNoTracking()
                    .Select(h => new TautulliHistoryRecord
                    {
                        PlexKey = h.PlexKey,
                        WatchedAt = h.WatchedAt,
                        Duration = h.Duration,
                        PercentComplete = h.PercentComplete,
                        User = h.User
                    })
                    .ToListAsync();
            })
            : Task.FromResult(new List<TautulliHistoryRecord>());

        Task<(List<SeerRequestRecord> Records, List<UserMapping> Mappings, ILookup<(int, int), int> Coverage, Dictionary<SeerRequestRecord, string> States)?> seerTask = seerCurrent
            ? Task.Run(async () =>
            {
                using var db = await factory.CreateDbContextAsync();
                db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
                var records = await db.SeerRequestRecords.ToListAsync();
                var mappings = await db.UserMappings.ToListAsync();
                var expected = await (from episode in db.SonarrEpisodeRecords
                    join series in db.SonarrSeriesRecords on episode.SonarrSeriesRecordId equals series.Id
                    select new { series.TvdbId, episode.SeasonNumber, episode.EpisodeNumber }).ToListAsync();
                return ((List<SeerRequestRecord>, List<UserMapping>, ILookup<(int, int), int>, Dictionary<SeerRequestRecord, string>)?)
                    (records, mappings, expected.ToLookup(x => (x.TvdbId, x.SeasonNumber), x => x.EpisodeNumber), RequestInsights.WaitingFor(records, await db.SonarrSeriesRecords.ToListAsync(), await db.RadarrMovieRecords.ToListAsync(), await missingTask));
            })
            : Task.FromResult<(List<SeerRequestRecord>, List<UserMapping>, ILookup<(int, int), int>, Dictionary<SeerRequestRecord, string>)?>(null);

        await Task.WhenAll(moviesTask, episodesTask, historyTask, seerTask);

        var movies = await moviesTask;
        var episodes = await episodesTask;
        var plays = (await historyTask).ToLookup(h => h.PlexKey);
        Dictionary<int, Requests>? byPeriod = null;
        if (await seerTask is var (records, mappings, coverage, states))
        {
            var tvCurrent = sources.Any(i => i.SettingsTab == "sonarr") &&
                sources.Where(i => i.SettingsTab == "sonarr").All(i => i.State == SourceHealthState.Healthy);
            byPeriod = Periods.ToDictionary(days => days, days => RequestInsights.Summarize(
                RequestedWithin(records, now, days), mappings, movies, episodes, plays, coverage, canMeasure, tvCurrent, states));
        }
        return new(movies, episodes, plays, byPeriod, canMeasure, Current("Plex"), now, await missingTask, await removedTask, await goneTask, await waitingTask, await replacedTask);
    }

    public static Activity BuildActivity(ActivitySnapshot snapshot, int days) =>
        new(Summarize(snapshot.Movies, snapshot.Plays, snapshot.LoadedAtUtc, days, snapshot.CanMeasure),
            Summarize(snapshot.Episodes, snapshot.Plays, snapshot.LoadedAtUtc, days, snapshot.CanMeasure),
            snapshot.Requests?.GetValueOrDefault(days),
            snapshot.CanMeasure,
            snapshot.PlexCurrent,
            snapshot.Missing,
            snapshot.Removed,
            snapshot.Gone,
            snapshot.Waiting,
            [.. snapshot.Replaced.Where(r => r.Date >= snapshot.LoadedAtUtc.AddDays(-days))]);

    public static List<SeerRequestRecord> RequestedWithin(List<SeerRequestRecord> records, DateTime now, int days) =>
        records.Where(r => r.CreatedAt >= now.AddDays(-days) && r.CreatedAt <= now).ToList();

    public async Task<Activity> LoadAsync(int days) =>
        BuildActivity(await LoadSnapshotAsync(), days);

    public async Task<ActivityDetails> LoadDetailsAsync(int days)
    {
        var now = DateTime.UtcNow;
        var start = now.AddDays(-days);
        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var names = await MovieNames.LoadAsync(db);
        var items = (await db.PlexMovieRecords.Select(m => new { m.PlexKey, m.Title, m.Year, m.AddedAt }).ToListAsync())
            .Select(m => new NamedItem(m.PlexKey, names.Of(m.Title, m.Year), m.AddedAt, false, "plex-movie:" + m.PlexKey)).ToList();
        items.AddRange(await (from e in db.PlexEpisodeRecords
            join show in db.PlexShowRecords on e.ShowPlexKey equals show.PlexKey
            select new NamedItem(e.PlexKey, show.Title, e.AddedAt, true, "plex-show:" + show.PlexKey)).ToListAsync());
        var plays = await db.TautulliHistoryRecords.Where(h => h.WatchedAt >= start && h.WatchedAt <= now).ToListAsync();
        var made = await db.SeerRequestRecords.Where(r => r.CreatedAt >= start && r.CreatedAt <= now).ToListAsync();
        // Seer does not always give a title, so prefer the one Radarr or Sonarr has.
        var movies = await db.RadarrMovieRecords.ToListAsync();
        var movieTitles = movies.ToLookup(m => m.TmdbId, m => names.Of(m.Title, m.Year));
        var series = await db.SonarrSeriesRecords.ToListAsync();
        var showTitles = series.ToLookup(s => s.TvdbId, s => s.Title);
        foreach (var r in made)
            r.Title = (r.MediaType == "movie" ? movieTitles[r.TmdbId ?? 0] : showTitles[r.TvdbId ?? 0]).FirstOrDefault() ?? r.Title;
        var details = BuildDetails(items, plays, made, start, now, RequestInsights.WaitingFor(made, series, movies, await missing.LoadMissingAsync()));
        var keys = details.Requests.Select(r => r.Key).OfType<string>().Distinct().ToList();
        var here = (await db.Titles.Where(m => keys.Contains(m.StableKey)).Select(m => m.StableKey).Distinct().ToListAsync()).ToHashSet();
        return details with { Requests = [.. details.Requests.Select(r => r with { InLibrary = r.Fulfilled || (r.Key != null && here.Contains(r.Key)) })] };
    }

    public static ActivityDetails BuildDetails(List<NamedItem> items, List<TautulliHistoryRecord> plays,
        List<SeerRequestRecord> requests, DateTime start, DateTime now, Dictionary<SeerRequestRecord, string>? states = null)
    {
        var byKey = items.Where(i => !string.IsNullOrWhiteSpace(i.Key)).DistinctBy(i => i.Key).ToDictionary(i => i.Key);
        var added = byKey.Values.Where(i => i.Added >= start && i.Added <= now)
            .GroupBy(i => (i.Title, i.IsEpisode))
            .Select(g => new ActivityTitle(g.Key.Title, g.Key.IsEpisode ? g.Count() : 0, 0, g.Max(i => i.Added), g.First().TitleKey))
            .OrderByDescending(t => t.Latest).ToList();
        var watched = plays.Where(p => p.IsFinished && byKey.ContainsKey(p.PlexKey))
            .GroupBy(p => (byKey[p.PlexKey].Title, byKey[p.PlexKey].IsEpisode))
            .Select(g => new ActivityTitle(g.Key.Title, g.Count(), g.Select(p => p.User).Distinct(StringComparer.OrdinalIgnoreCase).Count(), g.Max(p => p.WatchedAt), byKey[g.First().PlexKey].TitleKey))
            .OrderByDescending(t => t.Viewers).ThenByDescending(t => t.Items).ThenBy(t => t.Title).ToList();
        var viewers = plays.Where(p => !string.IsNullOrWhiteSpace(p.User))
            .GroupBy(p => p.User, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ActivityViewer(g.MaxBy(p => p.WatchedAt)!.Viewer, g.Count(p => p.IsFinished), TimeSpan.FromSeconds(g.Sum(p => (long)p.Duration))))
            .OrderByDescending(v => v.Time).ToList();
        // The ones not fulfilled come first, as they explain the number above the list. The ones that wait for someone have their own list.
        var made = requests.Where(r => !RequestInsights.IsWaiting(r)).OrderBy(r => RequestInsights.IsFulfilled(r) ? 3 : states?.GetValueOrDefault(r) is RequestInsights.Airing or RequestInsights.NotReleased ? 2 : r.Status is 3 or 5 ? 1 : 0).ThenByDescending(r => r.CreatedAt)
            .Select(r => new ActivityRequest(r.Title, RequestInsights.IsFulfilled(r) ? "Fulfilled" : states?.GetValueOrDefault(r) ?? r.Status switch
            {
                3 => "Declined",
                5 => "Removed since",
                _ => "Waiting"
            }, r.RequestedByUsername, r.CreatedAt, RequestInsights.IsFulfilled(r), ActivityRequest.SeasonsText(r.RequestedSeasons),
                r.MediaType == "movie" ? r.TmdbId > 0 ? $"tmdb:{r.TmdbId}" : null : r.TvdbId > 0 ? $"tvdb:{r.TvdbId}" : null)).ToList();
        return new(added, watched, viewers, made);
    }

    public async Task<LibraryCounts> LoadLibraryCountsAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        // The same title can sit in several Plex libraries. Titles without an external id count individually.
        var movieIds = await db.PlexMovieRecords.Select(m => new { m.PlexKey, m.TmdbId }).ToListAsync();
        var showIds = await db.PlexShowRecords.Select(s => new { s.PlexKey, s.TvdbId }).ToListAsync();
        var movieFiles = await db.PlexMovieFileRecords.Where(f => !f.IsGone).Select(f => new MediaFile(f.FilePath, f.Size, true)).ToListAsync();
        var showFiles = await db.PlexEpisodeFileRecords.Where(f => !f.IsGone).Select(f => new MediaFile(f.FilePath, f.Size, false)).ToListAsync();
        return new(
            movieIds.DistinctBy(m => m.TmdbId > 0 ? m.TmdbId.ToString() : "key:" + m.PlexKey).Count(),
            showIds.DistinctBy(s => s.TvdbId > 0 ? s.TvdbId.ToString() : "key:" + s.PlexKey).Count(),
            // Multi-episode files are listed once per episode.
            movieFiles.Concat(showFiles).DistinctBy(f => f.Path).ToList());
    }

    public static Usage Summarize(List<LibraryItem> items, ILookup<string, TautulliHistoryRecord> plays,
        DateTime now, int days, bool canMeasure)
    {
        int added = 0, first = 0, cohort = 0, watched = 0, known = 0;
        var start = now.AddDays(-days);
        var seen = new HashSet<string>();
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Key) && !seen.Add(item.Key)) continue;
            var recent = item.Added >= start && item.Added <= now;
            if (recent) added++;
            if (!canMeasure || !item.IsKnown(plays)) continue;
            known++;
            var earliest = plays[item.Key].Where(w => w.IsFinished && w.WatchedAt <= now)
                .Min(w => (DateTime?)w.WatchedAt);
            if (earliest == null) continue;
            watched++;
            if (earliest >= start) first++;
            if (recent && plays[item.Key].Any(w => w.IsFinished && w.WatchedAt >= item.Added && w.WatchedAt <= now)) cohort++;
        }
        return new(added, first, cohort, watched, known, seen.Count + items.Count(i => string.IsNullOrWhiteSpace(i.Key)) - known);
    }
}
