using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public record LibraryItem(string Key, DateTime Added, int? Movie, int? Show, int Season, int Episode);
public record Usage(int Added, int FirstWatched, int NewWatched, int Watched, int Known, int Unknown);
public record Requests(int Total, int Available, double? AverageDays, int Timed, int Completed, int Known, int Unmapped);
public record Activity(Usage Movies, Usage Episodes, Requests? Requests, bool CanMeasure, bool PlexCurrent);
public record ActivitySnapshot(List<LibraryItem> Movies, List<LibraryItem> Episodes, ILookup<string, TautulliHistoryRecord> Plays, IReadOnlyDictionary<int, Requests>? Requests, bool CanMeasure, bool PlexCurrent, DateTime LoadedAtUtc);
public record LibraryCounts(int MovieCount, int ShowCount, List<MediaFile> Files);

public class DashboardInsights(IDbContextFactory<AppDbContext> factory, IServiceHealthService health)
{
    public static readonly int[] Periods = [7, 30, 90, 365];

    public async Task<ActivitySnapshot> LoadSnapshotAsync()
    {
        var sources = (await health.GetHealthSummaryAsync()).Items;
        bool Current(string name) => sources.Any(i => i.Name == name && i.State == SourceHealthState.Healthy);
        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var movies = await db.PlexMovieRecords.Select(m => new LibraryItem(m.PlexKey, m.AddedAt, m.TmdbId, null, 0, 0)).ToListAsync();
        var episodes = await (from e in db.PlexEpisodeRecords
            join show in db.PlexShowRecords on e.ShowPlexKey equals show.PlexKey into shows
            from show in shows.DefaultIfEmpty()
            select new LibraryItem(e.PlexKey, e.AddedAt, null, show == null ? null : show.TvdbId, e.SeasonNumber, e.EpisodeNumber)).ToListAsync();
        var canMeasure = Current("Tautulli") && Current("Plex");
        List<TautulliHistoryRecord> history = canMeasure ? await db.TautulliHistoryRecords.ToListAsync() : [];
        var plays = history.ToLookup(h => h.PlexKey);
        var now = DateTime.UtcNow;
        Dictionary<int, Requests>? requests = null;
        if (Current("Seer"))
        {
            var records = await db.SeerRequestRecords.ToListAsync();
            var mappings = await db.UserMappings.ToListAsync();
            var expected = await (from episode in db.SonarrEpisodeRecords
                join series in db.SonarrSeriesRecords on episode.SonarrSeriesRecordId equals series.Id
                select new { series.TvdbId, episode.SeasonNumber, episode.EpisodeNumber }).ToListAsync();
            var coverage = expected.ToLookup(x => (x.TvdbId, x.SeasonNumber), x => x.EpisodeNumber);
            var tvCurrent = sources.Any(i => i.SettingsTab == "sonarr") &&
                sources.Where(i => i.SettingsTab == "sonarr").All(i => i.State == SourceHealthState.Healthy);
            requests = Periods.ToDictionary(days => days, days => SummarizeRequests(
                RequestedWithin(records, now, days), mappings, movies, episodes, plays, coverage, canMeasure, tvCurrent));
        }
        return new(movies, episodes, plays, requests, canMeasure, Current("Plex"), now);
    }

    public static Activity BuildActivity(ActivitySnapshot snapshot, int days) =>
        new(Summarize(snapshot.Movies, snapshot.Plays, snapshot.LoadedAtUtc, days, snapshot.CanMeasure),
            Summarize(snapshot.Episodes, snapshot.Plays, snapshot.LoadedAtUtc, days, snapshot.CanMeasure),
            snapshot.Requests?.GetValueOrDefault(days),
            snapshot.CanMeasure,
            snapshot.PlexCurrent);

    public static List<SeerRequestRecord> RequestedWithin(List<SeerRequestRecord> records, DateTime now, int days) =>
        records.Where(r => r.CreatedAt >= now.AddDays(-days) && r.CreatedAt <= now).ToList();

    public async Task<Activity> LoadAsync(int days) =>
        BuildActivity(await LoadSnapshotAsync(), days);

    public async Task<LibraryCounts> LoadLibraryCountsAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        // The same title can sit in several Plex libraries. Titles without an external id count individually.
        var movieIds = await db.PlexMovieRecords.Select(m => new { m.PlexKey, m.TmdbId }).ToListAsync();
        var showIds = await db.PlexShowRecords.Select(s => new { s.PlexKey, s.TvdbId }).ToListAsync();
        var movieFiles = await db.PlexMovieFileRecords.Select(f => new MediaFile(f.FilePath, f.Size, true)).ToListAsync();
        var showFiles = await db.PlexEpisodeFileRecords.Select(f => new MediaFile(f.FilePath, f.Size, false)).ToListAsync();
        return new(
            movieIds.DistinctBy(m => m.TmdbId > 0 ? m.TmdbId.ToString() : "key:" + m.PlexKey).Count(),
            showIds.DistinctBy(s => s.TvdbId > 0 ? s.TvdbId.ToString() : "key:" + s.PlexKey).Count(),
            // Multi-episode files are listed once per episode.
            movieFiles.Concat(showFiles).DistinctBy(f => f.Path).ToList());
    }

    private static bool Known(LibraryItem item, ILookup<string, TautulliHistoryRecord> plays) =>
        !string.IsNullOrWhiteSpace(item.Key) && !plays[item.Key].Any(w => w.Duration == 0 && w.PercentComplete == 0);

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
            if (!canMeasure || !Known(item, plays)) continue;
            known++;
            var earliest = plays[item.Key].Where(w => w.PercentComplete >= 80 && w.WatchedAt <= now)
                .Min(w => (DateTime?)w.WatchedAt);
            if (earliest == null) continue;
            watched++;
            if (earliest >= start) first++;
            if (recent && plays[item.Key].Any(w => w.PercentComplete >= 80 && w.WatchedAt >= item.Added && w.WatchedAt <= now)) cohort++;
        }
        return new(added, first, cohort, watched, known, seen.Count + items.Count(i => string.IsNullOrWhiteSpace(i.Key)) - known);
    }

    public static Requests SummarizeRequests(List<SeerRequestRecord> records, List<UserMapping> mappings,
        List<LibraryItem> movies, List<LibraryItem> episodes, ILookup<string, TautulliHistoryRecord> plays,
        ILookup<(int, int), int> coverage, bool canMeasure, bool tvCurrent)
    {
        var available = records.Where(r => r.Available && r.Status != 3).ToList();
        var times = available.Where(r => r.FulfilledAt >= r.CreatedAt)
            .Select(r => (r.FulfilledAt!.Value - r.CreatedAt).TotalDays).ToList();

        // O(1) indexed lookups instead of O(R x E) linear scans
        var mappingBySeer = mappings
            .Where(m => !string.IsNullOrWhiteSpace(m.SeerUsername))
            .GroupBy(m => m.SeerUsername, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().TautulliUsername, StringComparer.OrdinalIgnoreCase);

        var moviesByTmdb = movies
            .Where(m => m.Movie.HasValue && m.Movie.Value > 0)
            .ToLookup(m => m.Movie!.Value);

        var episodesByShowSeason = episodes
            .Where(e => e.Show.HasValue && e.Show.Value > 0)
            .ToLookup(e => (e.Show!.Value, e.Season));

        int completed = 0, known = 0, unmapped = 0;
        foreach (var r in available)
        {
            mappingBySeer.TryGetValue(r.RequestedByUsername ?? string.Empty, out var user);
            if (string.IsNullOrWhiteSpace(user)) user = r.PlexUsername;
            if (string.IsNullOrWhiteSpace(user)) { unmapped++; continue; }
            if (!canMeasure || r.FulfilledAt == null || r.FulfilledAt < r.CreatedAt) continue;
            List<LibraryItem> required;
            if (r.MediaType == "movie" && r.TmdbId > 0)
            {
                required = moviesByTmdb[r.TmdbId.Value].ToList();
                if (required.Count != 1) continue;
            }
            else if (r.MediaType == "tv" && r.TvdbId is > 0 && tvCurrent && !string.IsNullOrEmpty(r.RequestedSeasons))
            {
                var seasons = r.RequestedSeasons.Split(',').Select(x => int.TryParse(x, out var n) ? n : -1).ToHashSet();
                var show = r.TvdbId.Value;
                required = [];
                bool allCovered = true;
                foreach (var s in seasons)
                {
                    if (!coverage.Contains((show, s))) { allCovered = false; break; }
                    var seasonEps = episodesByShowSeason[(show, s)].ToList();
                    if (!coverage[(show, s)].ToHashSet().SetEquals(seasonEps.Select(e => e.Episode)))
                    {
                        allCovered = false;
                        break;
                    }
                    required.AddRange(seasonEps);
                }
                if (!allCovered) continue;
            }
            else continue;
            if (required.Count == 0 || required.Any(i => !Known(i, plays))) continue;
            known++;
            if (required.All(i => plays[i.Key].Any(w => w.PercentComplete >= 80 && w.WatchedAt >= r.FulfilledAt &&
                string.Equals(user, w.User, StringComparison.OrdinalIgnoreCase)))) completed++;
        }
        return new(records.Count, available.Count, times.Count == 0 ? null : times.Average(), times.Count, completed, known, unmapped);
    }
}

public static class DashboardFilter
{
    public static bool Includes(MatchedMediaEntry m, string? filter) => filter switch
    {
        "matched" => m.Status is MatchStatus.AllThreeRadarr or MatchStatus.AllThreeSonarr,
        "missing-plex" => m.Status is MatchStatus.RadarrAndQbit or MatchStatus.SonarrAndQbit,
        "downloads" => Includes(m, "missing-plex") && m.IsDownloaded,
        "missing-arr" => m.Status == MatchStatus.PlexAndQbit,
        "missing-torrent" => m.Status is MatchStatus.PlexAndRadarr or MatchStatus.PlexAndSonarr,
        "plex-only" => m.Status == MatchStatus.PlexOnly,
        "unmanaged" => m.Status is MatchStatus.PlexAndQbit or MatchStatus.PlexOnly,
        "arr-only" => m.Status is MatchStatus.RadarrOnly or MatchStatus.SonarrOnly,
        "torrent-only" => m.Status == MatchStatus.QbitOnly,
        "recommended" => m.DeletionScore >= 60,
        "protected" => m.IsPolicyProtected,
        "favorites" => m.IsSuggestedFavorite && !m.IsPolicyProtected && !m.IsDeletionPausedDueToStaleSync,
        _ => true
    };

    public static long Savings(IEnumerable<MatchedMediaEntry> entries) => entries
        .Where(e => Includes(e, "recommended") && !e.IsPolicyProtected && !e.IsSeeding)
        .Sum(e => e.VerifiedBytes ?? 0);
}

public sealed class DashboardPanel(string name, Func<Task> load)
{
    public string Name => name;
    public bool Ready { get; private set; }
    public bool Busy { get; private set; }
    public Exception? Error { get; private set; }
    public async Task RefreshAsync()
    {
        if (Busy) return;
        Busy = true;
        Error = null;
        Ready = false;
        try { await load(); Ready = true; }
        catch (Exception ex) { Error = ex; }
        finally { Busy = false; }
    }
}
