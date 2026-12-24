using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public record LibraryItem(string Key, DateTime Added, int? Movie, int? Show, int Season, int Episode);
public record Usage(int Added, int FirstWatched, int NewWatched, int Watched, int Known, int Unknown);
public record Requests(int Total, int Available, double? AverageDays, int Timed, int Completed, int Known, int Unmapped);
public record Activity(Usage Movies, Usage Episodes, Requests? Requests, bool CanMeasure);

public class DashboardInsights(IDbContextFactory<AppDbContext> factory, IServiceHealthService health)
{
    public async Task<Activity> LoadAsync(int days)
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
        Requests? requests = null;
        if (Current("Seer"))
        {
            var records = await db.SeerRequestRecords.ToListAsync();
            var mappings = await db.UserMappings.ToListAsync();
            var expected = await (from episode in db.SonarrEpisodeRecords
                join series in db.SonarrSeriesRecords on episode.SonarrSeriesRecordId equals series.Id
                select new { series.TvdbId, episode.SeasonNumber, episode.EpisodeNumber }).ToListAsync();
            var coverage = expected.ToLookup(x => (x.TvdbId, x.SeasonNumber), x => x.EpisodeNumber);
            requests = SummarizeRequests(records, mappings, movies, episodes, plays, coverage,
                canMeasure, sources.Any(i => i.SettingsTab == "sonarr") &&
                sources.Where(i => i.SettingsTab == "sonarr").All(i => i.State == SourceHealthState.Healthy));
        }
        return new(Summarize(movies, plays, now, days, canMeasure),
            Summarize(episodes, plays, now, days, canMeasure), requests, canMeasure);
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
        int completed = 0, known = 0, unmapped = 0;
        foreach (var r in available)
        {
            var user = mappings.FirstOrDefault(m => string.Equals(m.SeerUsername, r.RequestedByUsername, StringComparison.OrdinalIgnoreCase))?.TautulliUsername;
            if (string.IsNullOrWhiteSpace(user)) user = r.PlexUsername;
            if (string.IsNullOrWhiteSpace(user)) { unmapped++; continue; }
            if (!canMeasure || r.FulfilledAt == null || r.FulfilledAt < r.CreatedAt) continue;
            List<LibraryItem> required;
            if (r.MediaType == "movie" && r.TmdbId > 0)
            {
                required = movies.Where(m => m.Movie == r.TmdbId).ToList();
                if (required.Count != 1) continue;
            }
            else if (r.MediaType == "tv" && r.TvdbId is > 0 && tvCurrent && !string.IsNullOrEmpty(r.RequestedSeasons))
            {
                var seasons = r.RequestedSeasons.Split(',').Select(x => int.TryParse(x, out var n) ? n : -1).ToHashSet();
                var show = r.TvdbId.Value;
                required = episodes.Where(e => e.Show == show && seasons.Contains(e.Season)).ToList();
                if (seasons.Any(s => !coverage.Contains((show, s)) ||
                    !coverage[(show, s)].ToHashSet().SetEquals(required.Where(e => e.Season == s).Select(e => e.Episode)))) continue;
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
