using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public record LibraryItem(string Key, DateTime Added, int? Movie, int? Show, int Season, int Episode);
public record Usage(int Added, int FirstWatched, int NewWatched, int Watched, int Known, int Unknown);
public record Requests(int Total, int Available, double? AverageDays, int Timed, int Completed, int Known, int Unmapped);
public record Activity(Usage Movies, Usage Episodes, Requests? Requests, bool CanMeasure, bool PlexCurrent);
public record ActivitySnapshot(List<LibraryItem> Movies, List<LibraryItem> Episodes, ILookup<string, TautulliHistoryRecord> Plays, IReadOnlyDictionary<int, Requests>? Requests, bool CanMeasure, bool PlexCurrent, DateTime LoadedAtUtc);
public record ActivityTitle(string Title, int Items, int Viewers, DateTime Latest, string? Key = null);
public record ActivityViewer(string User, int Plays, TimeSpan Time);
public record ActivityRequest(string Title, string State, string User, DateTime CreatedAt, bool Fulfilled, string? Seasons = null, string? Key = null)
{
    /// <summary>It has something to open: a show that waits for its last episodes does, one that has not started does not.</summary>
    public bool InLibrary { get; init; }

    /// <summary>"Season 2", "Seasons 1-3" or "Seasons 1, 4", from the numbers Seer gives.</summary>
    public static string? SeasonsText(string? requested)
    {
        var numbers = (requested ?? "").Split(',').Select(s => int.TryParse(s, out var n) ? n : -1).Where(n => n >= 0).Distinct().Order().ToList();
        if (numbers.Count == 0) return null;
        if (numbers.Count == 1) return numbers[0] == 0 ? "Specials" : $"Season {numbers[0]}";
        return "Seasons " + (numbers[^1] - numbers[0] == numbers.Count - 1 ? $"{numbers[0]}-{numbers[^1]}" : string.Join(", ", numbers));
    }
}
public record ActivityDetails(List<ActivityTitle> Added, List<ActivityTitle> Watched, List<ActivityViewer> Viewers, List<ActivityRequest> Requests);
/// <summary>A movie or an episode. Episodes carry the title of their show, so they are listed as one row per show.</summary>
public record NamedItem(string Key, string Title, DateTime Added, bool IsEpisode, string? TitleKey = null);
public record LibraryCounts(int MovieCount, int ShowCount, List<MediaFile> Files);

/// <summary>Files that take space again because they aren't hardlinks to <see cref="Original"/>.</summary>
public record MissingHardlink(string Original, List<string> Copies, long Size);

public class DashboardInsights(IDbContextFactory<AppDbContext> factory, IServiceHealthService health)
{
    public static readonly int[] Periods = [7, 30, 90, 365];

    /// <summary>What the last scan found, largest first.</summary>
    public async Task<List<MissingHardlink>> LoadMissingHardlinksAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        var copies = await db.FileRecords.AsNoTracking().Where(f => f.CopyOf != null).ToListAsync();
        return copies.GroupBy(f => f.CopyOf!)
            .Select(g => new MissingHardlink(g.Key, g.Select(f => f.FilePath).Order(StringComparer.Ordinal).ToList(),
                // Paths that already share their space with each other count once.
                g.DistinctBy(f => f.Identity).Sum(f => f.Allocated)))
            .OrderByDescending(m => m.Size).ToList();
    }

    /// <summary>
    /// Shows that are not monitored, while a season without files still is. Nothing downloads it, but Seer shows it as requested already.
    /// </summary>
    public async Task<List<SonarrSeriesRecord>> LoadBlockedShowsAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        // Seer may not use every Sonarr. The ones it uses have requested shows that no other Sonarr has.
        var requested = db.SonarrSeriesRecords.Where(s => s.TvdbId > 0 && db.SeerRequestRecords.Any(r => r.TvdbId == s.TvdbId)
            && !db.SonarrSeriesRecords.Any(o => o.TvdbId == s.TvdbId && o.SonarrInstanceId != s.SonarrInstanceId));
        return await db.SonarrSeriesRecords.AsNoTracking()
            .Where(s => !s.Monitored && s.EmptySeasons != null && s.EmptySeasons != "" && requested.Any(r => r.SonarrInstanceId == s.SonarrInstanceId))
            .OrderBy(s => s.Title).ToListAsync();
    }

    /// <summary>What to do about the next season of a show, also when the only problem is that nobody can request it.</summary>
    /// <param name="show">All rows of the show.</param>
    public async Task<NextSeason?> LoadNextSeasonAsync(IReadOnlyCollection<MatchedMediaEntry> show)
    {
        if (NextSeason.For(show, DateTime.UtcNow) is { } next) return next;
        var ids = MonitoringItem.SeriesOf(show).Where(s => !s.Monitored && !string.IsNullOrEmpty(s.EmptySeasons)).Select(s => s.Id).ToHashSet();
        if (ids.Count == 0) return null;
        return (await LoadBlockedShowsAsync()).FirstOrDefault(s => ids.Contains(s.Id)) is { } blocked
            ? new(false, new(blocked.Title, blocked, null, null, 0), Unblock: true) : null;
    }

    public async Task<ActivitySnapshot> LoadSnapshotAsync(ServiceHealthSummary? preloadedHealth = null)
    {
        var now = DateTime.UtcNow;
        var sources = (preloadedHealth ?? await health.GetHealthSummaryAsync()).Items;
        bool Current(string name) => sources.Any(i => i.Name == name && i.State == SourceHealthState.Healthy);
        var canMeasure = Current("Tautulli") && Current("Plex");
        var seerCurrent = Current("Seer");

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

        Task<(List<SeerRequestRecord> Records, List<UserMapping> Mappings, ILookup<(int, int), int> Coverage)?> seerTask = seerCurrent
            ? Task.Run(async () =>
            {
                using var db = await factory.CreateDbContextAsync();
                db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
                var records = await db.SeerRequestRecords.ToListAsync();
                var mappings = await db.UserMappings.ToListAsync();
                var expected = await (from episode in db.SonarrEpisodeRecords
                    join series in db.SonarrSeriesRecords on episode.SonarrSeriesRecordId equals series.Id
                    select new { series.TvdbId, episode.SeasonNumber, episode.EpisodeNumber }).ToListAsync();
                return ((List<SeerRequestRecord>, List<UserMapping>, ILookup<(int, int), int>)?)
                    (records, mappings, expected.ToLookup(x => (x.TvdbId, x.SeasonNumber), x => x.EpisodeNumber));
            })
            : Task.FromResult<(List<SeerRequestRecord>, List<UserMapping>, ILookup<(int, int), int>)?>(null);

        await Task.WhenAll(moviesTask, episodesTask, historyTask, seerTask);

        var movies = await moviesTask;
        var episodes = await episodesTask;
        var plays = (await historyTask).ToLookup(h => h.PlexKey);
        Dictionary<int, Requests>? requests = null;
        if (await seerTask is var (records, mappings, coverage))
        {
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

    public async Task<ActivityDetails> LoadDetailsAsync(int days)
    {
        var now = DateTime.UtcNow;
        var start = now.AddDays(-days);
        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var items = await db.PlexMovieRecords.Select(m => new NamedItem(m.PlexKey, m.Title, m.AddedAt, false, "plex-movie:" + m.PlexKey)).ToListAsync();
        items.AddRange(await (from e in db.PlexEpisodeRecords
            join show in db.PlexShowRecords on e.ShowPlexKey equals show.PlexKey
            select new NamedItem(e.PlexKey, show.Title, e.AddedAt, true, "plex-show:" + show.PlexKey)).ToListAsync());
        var plays = await db.TautulliHistoryRecords.Where(h => h.WatchedAt >= start && h.WatchedAt <= now).ToListAsync();
        var requests = await db.SeerRequestRecords.Where(r => r.CreatedAt >= start && r.CreatedAt <= now).ToListAsync();
        // Seer does not always give a title, so prefer the one Radarr or Sonarr has.
        var movieTitles = (await db.RadarrMovieRecords.Select(m => new { m.TmdbId, m.Title }).ToListAsync()).ToLookup(m => m.TmdbId, m => m.Title);
        var showTitles = (await db.SonarrSeriesRecords.Select(s => new { s.TvdbId, s.Title }).ToListAsync()).ToLookup(s => s.TvdbId, s => s.Title);
        foreach (var r in requests)
            r.Title = (r.MediaType == "movie" ? movieTitles[r.TmdbId ?? 0] : showTitles[r.TvdbId ?? 0]).FirstOrDefault() ?? r.Title;
        var details = BuildDetails(items, plays, requests, start, now);
        var keys = details.Requests.Select(r => r.Key).OfType<string>().Distinct().ToList();
        var here = (await db.MatchedMediaRecords.Where(m => keys.Contains(m.StableKey)).Select(m => m.StableKey).Distinct().ToListAsync()).ToHashSet();
        return details with { Requests = [.. details.Requests.Select(r => r with { InLibrary = r.Fulfilled || (r.Key != null && here.Contains(r.Key)) })] };
    }

    public static ActivityDetails BuildDetails(List<NamedItem> items, List<TautulliHistoryRecord> plays,
        List<SeerRequestRecord> requests, DateTime start, DateTime now)
    {
        var byKey = items.Where(i => !string.IsNullOrWhiteSpace(i.Key)).DistinctBy(i => i.Key).ToDictionary(i => i.Key);
        var added = byKey.Values.Where(i => i.Added >= start && i.Added <= now)
            .GroupBy(i => (i.Title, i.IsEpisode))
            .Select(g => new ActivityTitle(g.Key.Title, g.Key.IsEpisode ? g.Count() : 0, 0, g.Max(i => i.Added), g.First().TitleKey))
            .OrderByDescending(t => t.Latest).ToList();
        var watched = plays.Where(p => p.PercentComplete >= 80 && byKey.ContainsKey(p.PlexKey))
            .GroupBy(p => (byKey[p.PlexKey].Title, byKey[p.PlexKey].IsEpisode))
            .Select(g => new ActivityTitle(g.Key.Title, g.Count(), g.Select(p => p.User).Distinct(StringComparer.OrdinalIgnoreCase).Count(), g.Max(p => p.WatchedAt), byKey[g.First().PlexKey].TitleKey))
            .OrderByDescending(t => t.Viewers).ThenByDescending(t => t.Items).ThenBy(t => t.Title).ToList();
        var viewers = plays.Where(p => !string.IsNullOrWhiteSpace(p.User))
            .GroupBy(p => p.User, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ActivityViewer(g.Key, g.Count(p => p.PercentComplete >= 80), TimeSpan.FromSeconds(g.Sum(p => (long)p.Duration))))
            .OrderByDescending(v => v.Time).ToList();
        // The ones not fulfilled come first, as they explain the number above the list.
        var made = requests.OrderBy(r => IsFulfilled(r) ? 2 : r.Status is 3 or 5 ? 1 : 0).ThenByDescending(r => r.CreatedAt)
            .Select(r => new ActivityRequest(r.Title, IsFulfilled(r) ? "Fulfilled" : r.Status switch
            {
                1 => "Not approved yet",
                3 => "Declined",
                4 => "Failed",
                5 => "Removed since",
                _ => "Waiting"
            }, r.RequestedByUsername, r.CreatedAt, IsFulfilled(r), ActivityRequest.SeasonsText(r.RequestedSeasons),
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

    private static bool IsFulfilled(SeerRequestRecord request) => request.Available && request.Status != 3;

    public static Requests SummarizeRequests(List<SeerRequestRecord> records, List<UserMapping> mappings,
        List<LibraryItem> movies, List<LibraryItem> episodes, ILookup<string, TautulliHistoryRecord> plays,
        ILookup<(int, int), int> coverage, bool canMeasure, bool tvCurrent)
    {
        var available = records.Where(IsFulfilled).ToList();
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
    public static bool Includes(MatchedMediaEntry m, string? filter) =>
        Includes(m.Status, m.IsDownloaded, m.DeletionScore, m.IsPolicyProtected, m.IsSuggestedFavorite, m.IsDeletionPausedDueToStaleSync, m.RetentionPolicy == RetentionPolicyType.Delete, m.ShouldUnmonitor, m.DeletionLevel, filter);

    public static bool Includes(MatchedMediaRecord m, string? filter) =>
        Includes(m.Status, m.IsDownloaded, m.DeletionScore, m.IsPolicyProtected, m.IsSuggestedFavorite, m.IsDeletionPausedDueToStaleSync, m.RetentionPolicy == RetentionPolicyType.Delete, m.ShouldUnmonitor, m.DeletionLevel, filter);

    private static bool Includes(MatchStatus status, bool isDownloaded, int deletionScore, bool isPolicyProtected, bool isSuggestedFavorite, bool isDeletionPaused, bool isMarked, bool shouldUnmonitor, DeletionPriority level, string? filter) => filter switch
    {
        "matched" => status is MatchStatus.AllThreeRadarr or MatchStatus.AllThreeSonarr,
        "missing-plex" => status is MatchStatus.RadarrAndQbit or MatchStatus.SonarrAndQbit,
        "downloads" => status is MatchStatus.RadarrAndQbit or MatchStatus.SonarrAndQbit && isDownloaded,
        "missing-arr" => status == MatchStatus.PlexAndQbit,
        "missing-torrent" => status is MatchStatus.PlexAndRadarr or MatchStatus.PlexAndSonarr,
        "plex-only" => status == MatchStatus.PlexOnly,
        "unmanaged" => status is MatchStatus.PlexAndQbit or MatchStatus.PlexOnly,
        // Without a file it is only wanted or not released yet, which is for Radarr and Sonarr to follow.
        "arr-only" => status is (MatchStatus.RadarrOnly or MatchStatus.SonarrOnly) && isDownloaded,
        "torrent-only" => status == MatchStatus.QbitOnly,
        "recommended" => deletionScore >= 60 && !isMarked,
        "weaker" => level != DeletionPriority.None && deletionScore < 60 && !isMarked,
        "marked" => isMarked,
        "unmonitor" => shouldUnmonitor,
        "protected" => isPolicyProtected,
        "favorites" => isSuggestedFavorite && !isPolicyProtected && !isDeletionPaused,
        _ => true
    };

    public static long Savings(IEnumerable<MatchedMediaEntry> entries) => entries
        .Where(e => Includes(e, "recommended") && !e.IsPolicyProtected && !e.IsSeeding)
        .Sum(e => e.VerifiedBytes ?? 0);
}

/// <summary>One line of the cleanup list: a movie, a download, a whole show, or a season that was marked on its own.</summary>
public sealed record CleanupItem(MatchedMediaRecord Row, List<MatchedMediaRecord> Parts)
{
    public long Size => Parts.Sum(p => p.VerifiedBytes ?? 0);
    public int Score => Parts.Max(p => p.DeletionScore);
    /// <summary>What to mark: files that come later are not part of it, unlike the seasons of a show.</summary>
    public List<MatchedMediaRecord> MarkRows => Row.IsWholeShow ? [Row] : Parts;
    /// <summary>What to keep: the title when all of it is here, so that a better file later is kept too.</summary>
    public List<MatchedMediaRecord> KeepRows => Row.IsVersion ? Parts : [Row];
    /// <summary>A file of a movie that has others too also says which one it is.</summary>
    public string Name => Parts.Count == 1 && Row.IsVersion ? $"{Row.Title} · {MediaQuality.OfFile(Row.FileName)}" : Row.Title;
    public int Versions => Row.IsWholeShow ? 0 : Parts.Count;
    public int Seasons => Row.IsWholeShow ? Parts.Where(p => p.IsSeasonGroup).Select(p => p.SeasonNumber).Distinct().Count() : 0;
    /// <summary>The longest one also warns that the title may be downloaded again.</summary>
    public string? Reason => Parts.Select(p => p.TopDeletionReason).MaxBy(r => r?.Length ?? 0);
    /// <summary>What protects it now, if anything does.</summary>
    public string? HeldBy => Parts.FirstOrDefault(p => p.DeletionScore == 0 && p.DeletionRule != "")?.DeletionRule;

    /// <summary>Joins the seasons of a show when all of them are in <paramref name="rows"/>.</summary>
    public static List<CleanupItem> Group(IEnumerable<MatchedMediaRecord> rows, IEnumerable<MatchedMediaRecord> all)
    {
        var parts = all.Where(m => m.TotalSize > 0 && RetentionPolicyService.IsShowKey(m.StableKey))
            .GroupBy(m => m.StableKey).ToDictionary(g => g.Key, g => g.Count());
        var files = all.Where(m => m.TotalSize > 0 && RetentionPolicyService.IsMovieKey(m.StableKey))
            .GroupBy(m => m.StableKey).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Count());
        return rows.GroupBy(m => m.StableKey).SelectMany(g => parts.TryGetValue(g.Key, out var count) && count == g.Count()
                ? [Show(g.ToList())]
                : files.TryGetValue(g.Key, out var versions) ? [Movie(g.ToList(), versions)]
                : g.Select(m => new CleanupItem(m, [m])))
            .OrderByDescending(i => i.Size).ThenByDescending(i => i.Score).ToList();
    }

    /// <summary>Ranks rows for the Cleanup table: by score, then by the space the whole title frees. The rows of a title stay together.</summary>
    public static void Rank(IEnumerable<MatchedMediaEntry> entries)
    {
        var rank = 0;
        foreach (var entry in entries
            .GroupBy(e => TitleRow.KeyOf(RetentionPolicyService.Keys(e).First(), e.RetentionPolicy, e.IsPolicyProtected, e.DeletionLevel, e.TotalSize, e))
            .OrderByDescending(g => g.Max(e => e.DeletionScore)).ThenByDescending(g => g.Sum(e => e.VerifiedBytes ?? 0))
            .ThenByDescending(g => g.Max(e => e.ShownScore)).ThenByDescending(g => g.Sum(e => e.TotalSize))
            .SelectMany(g => g.OrderBy(e => e.SeasonNumber ?? e.PlexEpisode?.SeasonNumber)))
            entry.CleanupRank = rank++;
    }

    private static CleanupItem Movie(List<MatchedMediaRecord> parts, int versions)
    {
        foreach (var part in parts) part.IsVersion = true;
        return parts.Count == 1 ? new(parts[0], parts) : new(new MatchedMediaRecord
        {
            Id = parts[0].Id, FileName = parts[0].FileName, Title = parts[0].Title, StableKey = parts[0].StableKey, IsVersion = parts.Count < versions
        }, parts);
    }

    private static CleanupItem Show(List<MatchedMediaRecord> parts)
    {
        var name = (parts.FirstOrDefault(p => p.IsSeasonGroup) ?? parts[0]).FileName;
        return new(new MatchedMediaRecord
        {
            Id = parts[0].Id,
            FileName = System.Text.RegularExpressions.Regex.Replace(name, @" - Season \d+$", ""),
            StableKey = parts[0].StableKey,
            IsWholeShow = true
        }, parts);
    }
}

/// <summary>A continuing show, and how much of its latest season someone watched.</summary>
public sealed record MonitoringItem(string Title, SonarrSeriesRecord? Series, SeasonInterest? Interest, string? RequestedBy, long Size)
{
    public string Reason => string.Join(" · ", new[]
    {
        Interest == null ? null : $"Season {Interest.Season}: {Interest.Completed} of {Interest.Total} watched{(Interest.User != null ? $" by {Interest.User}" : "")}",
        Interest?.LastWatched is { } last ? $"last played {FormattingHelper.FormatAgo(last)}" : RequestedBy != null ? $"never played, requested by {RequestedBy}" : "never played"
    }.OfType<string>());

    /// <summary>Shows to stop: nobody finished the latest season. The largest first, because their next season is likely large too.</summary>
    public static List<MonitoringItem> ToStop(IEnumerable<MatchedMediaEntry> entries, DateTime now) =>
        [.. entries.Where(e => e.ShouldUnmonitor).GroupBy(Key).Select(show => Create([.. show], now)).OrderByDescending(i => i.Size)];

    /// <summary>Shows that someone keeps up with, while their next season is not downloaded. The last watched first.</summary>
    public static List<MonitoringItem> ToStart(IEnumerable<MatchedMediaEntry> entries, DateTime now) =>
        [.. entries.GroupBy(Key).Where(show =>
            {
                var series = SeriesOf(show).ToList();
                return series.Any(s => s.IsContinuing) && !series.Any(s => s.WillDownloadMore)
                    && !show.Any(e => e.RetentionPolicy is RetentionPolicyType.Delete or RetentionPolicyType.Disposable);
            })
            .Select(show => Create([.. show], now)).Where(i => i.Interest is { IsFinished: true }).OrderByDescending(i => i.Interest!.LastWatched)];

    private static string? Key(MatchedMediaEntry entry) => RetentionPolicyService.Keys(entry).FirstOrDefault();

    public static IEnumerable<SonarrSeriesRecord> SeriesOf(IEnumerable<MatchedMediaEntry> show) =>
        show.SelectMany(e => e.GroupedEntries.Append(e)).Select(e => e.SonarrSeries ?? e.SonarrEpisode?.Series).OfType<SonarrSeriesRecord>();

    private static MonitoringItem Create(List<MatchedMediaEntry> show, DateTime now)
    {
        var series = SeriesOf(show).OrderByDescending(s => s.WillDownloadMore).ThenByDescending(s => s.IsContinuing).FirstOrDefault();
        return new(series?.Title ?? show[0].FileName, series, SeasonInterest.For(show, now),
            show.Select(e => e.SeerRequest).OfType<SeerRequestRecord>().MaxBy(r => r.CreatedAt)?.RequestedByUsername, show.Sum(e => e.TotalSize));
    }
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
