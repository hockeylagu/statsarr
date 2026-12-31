using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public record LibraryItem(string Key, DateTime Added, int? Movie, int? Show, int Season, int Episode);
public record Usage(int Added, int FirstWatched, int NewWatched, int Watched, int Known, int Unknown);
public record Requests(int Total, int Available, double? AverageDays, int Timed, int Completed, int Known, int Unmapped, int Airing = 0, int NotReleased = 0, int Waiting = 0)
{
    /// <summary>What is still airing or not released is on its way, and what waits for someone has its own number, so only other requests make this "18 of 19".</summary>
    public string Summary => $"{Available:N0}{(Available + Airing + NotReleased + Waiting < Total || Airing + NotReleased + Waiting == 0 ? $" of {Total:N0}" : "")} fulfilled"
        + (Airing > 0 ? $" · {Airing:N0} airing" : "") + (NotReleased > 0 ? $" · {NotReleased:N0} not released" : "");
}
/// <summary>A title that is gone from Radarr, Sonarr or Seer.</summary>
/// <param name="From">The instances it is gone from, and Seer.</param>
/// <param name="HadFiles">Null when only its request is gone.</param>
/// <param name="InLibrary">Another app still has it.</param>
public record RemovedTitle(string Title, List<string> From, bool? HadFiles, string? RequestedBy, DateTime LastSeenAt, DateTime RemovedAt, string? Key, bool InLibrary);

/// <summary>A movie or the episodes of a show that are out and monitored, but have no file.</summary>
/// <param name="Episodes">None for a movie.</param>
/// <param name="Since">When the last one came out, or was added.</param>
/// <param name="Url">Its page in Radarr or Sonarr, when the browser can open it.</param>
public record MissingFile(string Title, int Id, List<(int Season, int Episode)> Episodes, string App, DateTime Since, string? Url)
{
    /// <summary>Such as "S01E03, S01E04" or "12 episodes".</summary>
    public string What => Episodes.Count == 0 ? "" : Episodes.Count > 3 ? $"{Episodes.Count:N0} episodes" : string.Join(", ", Episodes.Order().Select(e => FormattingHelper.Episode(e.Season, e.Episode)));

    public static string Summary(IReadOnlyCollection<MissingFile> missing)
    {
        return Summary(missing.Count(m => m.Episodes.Count == 0), missing.Sum(m => m.Episodes.Count));
    }

    /// <summary>Such as "2 movies · 1 episode".</summary>
    public static string Summary(int movies, int episodes)
    {
        return string.Join(" · ", new[] { movies > 0 ? FormattingHelper.Count(movies, "movie") : null, episodes > 0 ? FormattingHelper.Count(episodes, "episode") : null }.OfType<string>());
    }
}

/// <summary>A file that Plex still lists, although it is gone from the disk.</summary>
/// <param name="What">Which one it is: its quality, or its episode.</param>
/// <param name="Copy">The same file in another folder, such as the download it came from.</param>
/// <param name="CopyBytes">What deleting that copy frees. 0 while a torrent uses it.</param>
/// <param name="Episodes">0 for a movie.</param>
public record GoneFile(string Title, string What, string Path, long Size, string? Key, string TitleKey, string? Copy = null, long CopyBytes = 0, bool CopySeeds = false, int? Season = null, int Episodes = 0)
{
    /// <summary>Its folder, with the one above it.</summary>
    public string? CopyFolder => Copy == null ? null : string.Join('/', Copy.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)[..^1].TakeLast(2));

    public static string Summary(IReadOnlyCollection<GoneFile> gone) => MissingFile.Summary(gone.Count(g => g.Episodes == 0), gone.Sum(g => g.Episodes));
}

/// <summary>A request that goes nowhere until someone opens Seer: to approve it, or because Seer could not send it on.</summary>
/// <param name="Url">Its page in Seer, when the browser can open it.</param>
public record WaitingRequest(string Title, string? Seasons, string User, DateTime CreatedAt, bool Failed, string? Url)
{
    public static string Summary(IReadOnlyCollection<WaitingRequest> waiting)
    {
        var failed = waiting.Count(r => r.Failed);
        return string.Join(" · ", new[] { waiting.Count > failed ? $"{waiting.Count - failed:N0} to approve" : null, failed > 0 ? $"{failed:N0} failed" : null }.OfType<string>());
    }
}

public record Activity(Usage Movies, Usage Episodes, Requests? Requests, bool CanMeasure, bool PlexCurrent, List<MissingFile> Missing, List<RemovedTitle> Removed, List<GoneFile> Gone, List<WaitingRequest> Waiting);
public record ActivitySnapshot(List<LibraryItem> Movies, List<LibraryItem> Episodes, ILookup<string, TautulliHistoryRecord> Plays, IReadOnlyDictionary<int, Requests>? Requests, bool CanMeasure, bool PlexCurrent, DateTime LoadedAtUtc, List<MissingFile> Missing, List<RemovedTitle> Removed, List<GoneFile> Gone, List<WaitingRequest> Waiting);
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
    /// <param name="without">Paths to leave out, also when others are copies of it.</param>
    public async Task<List<MissingHardlink>> LoadMissingHardlinksAsync(IReadOnlySet<string>? without = null)
    {
        using var db = await factory.CreateDbContextAsync();
        var copies = await db.FileRecords.AsNoTracking().Where(f => f.CopyOf != null).ToListAsync();
        if (without != null) copies.RemoveAll(f => without.Contains(f.FilePath) || without.Contains(f.CopyOf!));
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

    /// <summary>
    /// Shows that ended, with a file for every episode that Sonarr monitors. All it can still do is replace them with better ones.
    /// One that another Sonarr still waits for is left out, because a show is unmonitored in all of them.
    /// </summary>
    public async Task<List<SonarrSeriesRecord>> LoadFinishedShowsAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        var shows = await db.SonarrSeriesRecords.AsNoTracking().Where(s => s.Monitored)
            .Select(s => new
            {
                Series = s,
                Finished = s.Status == "ended" && s.EpisodeRecords.Any(e => e.Monitored) && !s.EpisodeRecords.Any(e => e.Monitored && e.FilePath == null)
            }).ToListAsync();
        return shows.GroupBy(s => RetentionPolicyService.ShowKey(s.Series)).Where(g => g.All(s => s.Finished))
            .Select(g => g.First().Series).OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>When the next season airs that Sonarr waits for, by the number of the show in Statsarr. Without a date it is left out.</summary>
    public async Task<Dictionary<int, DateTime>> LoadNextAiringAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        var episodes = await db.SonarrEpisodeRecords.AsNoTracking()
            .Where(e => e.Series!.Monitored && e.Series.EmptySeasons != null && e.Series.EmptySeasons != "" && e.FilePath == null && e.AirDateUtc != null)
            .Select(e => new { e.SonarrSeriesRecordId, e.SeasonNumber, e.AirDateUtc, e.Series!.EmptySeasons }).ToListAsync();
        var now = DateTime.UtcNow;
        return episodes.Where(e => e.EmptySeasons!.Split(',').Contains(e.SeasonNumber.ToString()))
            .GroupBy(e => e.SonarrSeriesRecordId).ToDictionary(g => g.Key, g => MonitoringItem.NextOf(g.Select(e => e.AirDateUtc!.Value), now)!.Value);
    }

    /// <summary>The shows to stop and to start again, as they were calculated with the scores.</summary>
    public async Task<(List<MonitoringItem> Stop, List<MonitoringItem> Start)> LoadNextSeasonsAsync()
    {
        var airs = await LoadNextAiringAsync();
        using var db = await factory.CreateDbContextAsync();
        var rows = await db.NextSeasons.AsNoTracking().Join(db.Titles, n => n.TitleId, t => t.Id, (n, t) => new { Show = n, t.FileName, t.StableKey }).ToListAsync();
        var series = await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).ToListAsync();
        var (byId, byShow, now) = (series.ToDictionary(s => s.Id), series.ToLookup(RetentionPolicyService.ShowKey), DateTime.UtcNow);
        var items = rows.Select(r =>
        {
            var show = r.Show.SonarrSeriesId is { } id ? byId.GetValueOrDefault(id) : null;
            // Each Sonarr can wait for another season of it.
            var next = MonitoringItem.NextOf(byShow[r.StableKey].Where(s => airs.ContainsKey(s.Id)).Select(s => airs[s.Id]), now);
            return (r.Show.Stop, Item: new MonitoringItem(show?.Title ?? r.FileName, show,
                r.Show.Season is { } season ? new(season, r.Show.Completed, r.Show.Total, r.Show.User, r.Show.LastWatched) : null, r.Show.RequestedBy, r.Show.SeasonSize, r.Show.Stop ? next : null) { TitleId = r.Show.TitleId });
        }).ToLookup(i => i.Stop, i => i.Item);
        return (MonitoringItem.InOrder(items[true], now), [.. items[false].OrderByDescending(i => i.Interest!.LastWatched)]);
    }

    /// <summary>The first play that Tautulli knows. Nothing is known about earlier ones.</summary>
    public async Task<DateTime?> LoadHistoryStartAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        return await db.TautulliHistoryRecords.MinAsync(h => (DateTime?)h.WatchedAt);
    }

    /// <summary>What to do about the next season of a show, or about one that ended, also when the only problem is that nobody can request it.</summary>
    /// <param name="show">All rows of the show.</param>
    public async Task<NextSeason?> LoadNextSeasonAsync(IReadOnlyCollection<MatchedMediaEntry> show)
    {
        if (NextSeason.For(show, DateTime.UtcNow) is { } next) return next;
        if (MonitoringItem.SeriesOf(show).FirstOrDefault(s => s is { Monitored: true, Status: "ended" }) is { } ended
            && (await LoadFinishedShowsAsync()).FirstOrDefault(s => RetentionPolicyService.ShowKey(s) == RetentionPolicyService.ShowKey(ended)) is { } finished)
            return new(true, new(finished.Title, finished, null, null, 0), Finished: true);
        var ids = MonitoringItem.SeriesOf(show).Where(s => !s.Monitored && !string.IsNullOrEmpty(s.EmptySeasons)).Select(s => s.Id).ToHashSet();
        if (ids.Count == 0) return null;
        return (await LoadBlockedShowsAsync()).FirstOrDefault(s => ids.Contains(s.Id)) is { } blocked
            ? new(false, new(blocked.Title, blocked, null, null, 0), Unblock: true) : null;
    }

    /// <summary>Seasons that Sonarr knows and does not download, and that no row of the show has. Seasons in a row are one line.</summary>
    /// <param name="show">All rows of the show.</param>
    public async Task<List<UnmonitoredSeasons>> LoadUnmonitoredSeasonsAsync(IReadOnlyCollection<MatchedMediaEntry> show)
    {
        var series = MonitoringItem.SeriesOf(show).DistinctBy(s => s.Id).ToList();
        if (series.Count == 0) return [];
        var ids = series.Select(s => s.Id).ToList();
        using var db = await factory.CreateDbContextAsync();
        var known = await db.SonarrEpisodeRecords.AsNoTracking().Where(e => ids.Contains(e.SonarrSeriesRecordId) && e.SeasonNumber > 0)
            .GroupBy(e => e.SeasonNumber).Select(g => new { Season = g.Key, Wanted = g.Any(e => e.Monitored || e.FilePath != null) }).OrderBy(g => g.Season).ToListAsync();
        var rows = show.Select(TitleRow.SeasonOf).ToHashSet();
        var first = show.Where(r => r.TotalSize > 0).Select(TitleRow.SeasonOf).Where(n => n > 0).Min() ?? int.MaxValue;
        var next = series.Where(s => s.WillDownloadMore).ToList();
        var later = next.Any(s => s.MonitorsNewSeasons == true) ? int.MaxValue
            : next.SelectMany(s => $"{s.EmptySeasons},{s.AiringSeasons}".Split(',', StringSplitOptions.RemoveEmptyEntries)).Select(int.Parse).DefaultIfEmpty(0).Max();

        List<UnmonitoredSeasons> found = [];
        int? previous = null;
        foreach (var season in known)
        {
            if (season.Wanted || rows.Contains(season.Season)) previous = null;
            else
            {
                var skipped = season.Season > first && season.Season < later;
                if (previous != null && found[^1].Skipped == skipped) found[^1] = found[^1] with { Last = season.Season };
                else found.Add(new(season.Season, season.Season, skipped));
                previous = season.Season;
            }
        }
        return found;
    }

    /// <summary>What Radarr and Sonarr should have by now, newest first. The first day is left out, because a download takes a while.</summary>
    public async Task<List<MissingFile>> LoadMissingAsync()
    {
        var before = DateTime.UtcNow.AddDays(-1);
        var links = await new AppLinkService(factory).GetAsync();
        using var db = await factory.CreateDbContextAsync();
        var movies = await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance)
            .Where(m => m.Monitored && m.FilePath == null && m.Status == "released" && m.WantedSince < before).ToListAsync();
        var episodes = await db.SonarrEpisodeRecords.AsNoTracking().Include(e => e.Series!.SonarrInstance)
            .Where(e => e.Monitored && e.Series!.Monitored && e.FilePath == null && e.AirDateUtc < before).ToListAsync();
        var names = await MovieNames.LoadAsync(db);
        return movies.Select(m => new MissingFile(names.Of(m.Title, m.Year), m.TmdbId, [], m.RadarrInstance?.Name ?? "Radarr", m.WantedSince!.Value, links.Radarr(m)))
            .Concat(episodes.GroupBy(e => e.SonarrSeriesRecordId).Select(g => (Series: g.First().Series!, Episodes: g.ToList()))
                .Select(g => new MissingFile(g.Series.Title, g.Series.TvdbId, g.Episodes.Select(e => (e.SeasonNumber, e.EpisodeNumber)).ToList(),
                    g.Series.SonarrInstance?.Name ?? "Sonarr", g.Episodes.Max(e => e.AirDateUtc!.Value), links.Sonarr(g.Series))))
            .OrderByDescending(m => m.Since).ToList();
    }

    /// <summary>What Plex still lists after it left the disk, by title. <see cref="GoneFiles"/> finds them before each matching.</summary>
    public async Task<List<GoneFile>> LoadGoneAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var movies = await db.PlexMovieFileRecords.Where(f => f.IsGone)
            .Select(f => new { f.FilePath, f.Size, f.Resolution, f.Movie!.PlexKey, f.Movie.Title, f.Movie.Year, f.Movie.TmdbId }).ToListAsync();
        var episodes = await (from f in db.PlexEpisodeFileRecords.Where(f => f.IsGone)
            join show in db.PlexShowRecords on f.Episode!.ShowPlexKey equals show.PlexKey
            select new { f.FilePath, f.Size, show.PlexKey, show.Title, show.TvdbId, f.Episode!.SeasonNumber, f.Episode.EpisodeNumber }).ToListAsync();
        if (movies.Count + episodes.Count == 0) return [];
        var names = await MovieNames.LoadAsync(db);

        List<GoneFile> gone =
        [
            .. movies.Select(m => new GoneFile(names.Of(m.Title, m.Year), MediaQuality.Of(new() { FileName = NameOf(m.FilePath), PlexFile = new() { Resolution = m.Resolution } }),
                m.FilePath, m.Size, m.TmdbId > 0 ? $"tmdb:{m.TmdbId}" : null, m.PlexKey)),
            // One file can hold several episodes.
            .. episodes.GroupBy(e => e.FilePath).Select(g => (First: g.OrderBy(e => e.EpisodeNumber).First(), Numbers: g.Select(e => e.EpisodeNumber).Distinct().Order().ToList()))
                .Select(g => new GoneFile(g.First.Title, $"S{g.First.SeasonNumber:00}" + string.Concat(g.Numbers.Select(n => $"E{n:00}")),
                    g.First.FilePath, g.First.Size, g.First.TvdbId > 0 ? $"tvdb:{g.First.TvdbId}" : null, g.First.PlexKey, Season: g.First.SeasonNumber, Episodes: g.Numbers.Count))
        ];

        var sizes = gone.Select(g => g.Size).Distinct().ToList();
        var copies = (await db.FileRecords.Where(f => sizes.Contains(f.Size)).ToListAsync()).ToLookup(f => (NameOf(f.FilePath), f.Size));
        var seeding = (await (from f in db.TorrentFileRecords.Where(f => sizes.Contains(f.Size))
                join t in db.TorrentRecords on f.TorrentRecordId equals t.Id
                select new { f.Name, f.Size, Torrent = t }).ToListAsync())
            .Where(f => f.Torrent.IsInUse).Select(f => (NameOf(f.Name), f.Size)).ToHashSet();
        return gone.Select(g =>
        {
            var name = (NameOf(g.Path), g.Size);
            var found = copies[name].OrderBy(f => f.FilePath, StringComparer.Ordinal).ToList();
            if (found.Count == 0) return g;
            var seeds = seeding.Contains(name);
            // Space that another path still uses is not freed.
            var bytes = seeds ? 0 : found.Where(f => f.Identity != null).GroupBy(f => f.Identity).Where(same => same.Count() >= same.Max(f => f.HardlinkCount)).Sum(same => same.First().Allocated);
            return g with { Copy = found[0].FilePath, CopyBytes = bytes, CopySeeds = seeds };
        }).OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.What, StringComparer.Ordinal).ToList();

        static string NameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    /// <summary>The requests that wait for someone in Seer, whenever they were made. The oldest waits longest, so it is first.</summary>
    public async Task<List<WaitingRequest>> LoadWaitingAsync()
    {
        var links = await new AppLinkService(factory).GetAsync();
        using var db = await factory.CreateDbContextAsync();
        if (string.IsNullOrEmpty(await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.SeerUrl).FirstOrDefaultAsync())) return [];
        return (await db.SeerRequestRecords.AsNoTracking().Where(r => r.Status == 1 || r.Status == 4).ToListAsync()).Where(IsWaiting).OrderBy(r => r.CreatedAt)
            .Select(r => new WaitingRequest(r.Title, ActivityRequest.SeasonsText(r.RequestedSeasons), r.RequestedByUsername, r.CreatedAt, r.Status == 4, links.Seer(r))).ToList();
    }

    /// <summary>What syncs no longer found, newest first. One line for a title that is gone from several apps, and none where it is back.</summary>
    public async Task<List<RemovedTitle>> LoadRemovedAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        var rows = await db.RemovedTitles.AsNoTracking().ToListAsync();
        if (rows.Count == 0) return [];
        var names = await MovieNames.LoadAsync(db);
        var back = (await db.RadarrMovieRecords.Select(m => new { m.RadarrInstance!.Name, m.TmdbId }).ToListAsync())
            .Select(m => (RemovedTitleRecord.Radarr, m.Name, RemovedTitleRecord.KeyOf(true, m.TmdbId))).ToHashSet();
        back.UnionWith((await db.SonarrSeriesRecords.Select(s => new { s.SonarrInstance!.Name, s.TvdbId }).ToListAsync())
            .Select(s => (RemovedTitleRecord.Sonarr, s.Name, RemovedTitleRecord.KeyOf(false, s.TvdbId))));
        back.UnionWith((await db.SeerRequestRecords.Select(r => new { r.MediaType, r.TmdbId, r.TvdbId }).ToListAsync())
            .Select(r => (RemovedTitleRecord.Seer, RemovedTitleRecord.Seer, RemovedTitleRecord.KeyOf(r.MediaType == "movie", r.MediaType == "movie" ? r.TmdbId : r.TvdbId))));
        rows.RemoveAll(r => r.Key != null && back.Contains((r.App, r.Instance, r.Key)));
        var keys = rows.Select(r => r.Key).OfType<string>().Distinct().ToList();
        var here = (await db.Titles.Where(m => keys.Contains(m.StableKey)).Select(m => m.StableKey).Distinct().ToListAsync()).ToHashSet();
        return rows.GroupBy(r => r.Key ?? $"row:{r.Id}").Select(g =>
        {
            // Radarr and Sonarr always have the name, and Seer does not. They also have the year, which a movie only needs when it shares its name.
            var newest = g.OrderBy(r => r.App == RemovedTitleRecord.Seer).ThenByDescending(r => r.RemovedAt).ToList();
            var last = newest.MaxBy(r => r.RemovedAt)!;
            return new RemovedTitle(newest[0].IsMovie ? names.Of(newest[0].Title, newest[0].Year) : newest[0].Title,
                newest.Select(r => r.Instance).Distinct().ToList(),
                newest.Any(r => r.HadFiles == true) ? true : newest.Any(r => r.HadFiles == false) ? false : null,
                newest.Select(r => r.RequestedBy).FirstOrDefault(u => !string.IsNullOrEmpty(u) && u != "Unknown"),
                last.LastSeenAt, last.RemovedAt, newest[0].Key, newest[0].Key is { } key && here.Contains(key));
        }).OrderByDescending(r => r.RemovedAt).ThenBy(r => r.Title).ToList();
    }

    public async Task<ActivitySnapshot> LoadSnapshotAsync(ServiceHealthSummary? preloadedHealth = null)
    {
        var now = DateTime.UtcNow;
        var sources = (preloadedHealth ?? await health.GetHealthSummaryAsync()).Items;
        bool Current(string name) => sources.Any(i => i.Name == name && i.State == SourceHealthState.Healthy);
        var canMeasure = Current("Tautulli") && Current("Plex");
        var seerCurrent = Current("Seer");

        var missingTask = Task.Run(LoadMissingAsync);
        var removedTask = Task.Run(LoadRemovedAsync);
        var goneTask = Task.Run(LoadGoneAsync);
        var waitingTask = Task.Run(LoadWaitingAsync);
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
                    (records, mappings, expected.ToLookup(x => (x.TvdbId, x.SeasonNumber), x => x.EpisodeNumber), WaitingFor(records, await db.SonarrSeriesRecords.ToListAsync(), await db.RadarrMovieRecords.ToListAsync(), await missingTask));
            })
            : Task.FromResult<(List<SeerRequestRecord>, List<UserMapping>, ILookup<(int, int), int>, Dictionary<SeerRequestRecord, string>)?>(null);

        await Task.WhenAll(moviesTask, episodesTask, historyTask, seerTask);

        var movies = await moviesTask;
        var episodes = await episodesTask;
        var plays = (await historyTask).ToLookup(h => h.PlexKey);
        Dictionary<int, Requests>? requests = null;
        if (await seerTask is var (records, mappings, coverage, states))
        {
            var tvCurrent = sources.Any(i => i.SettingsTab == "sonarr") &&
                sources.Where(i => i.SettingsTab == "sonarr").All(i => i.State == SourceHealthState.Healthy);
            requests = Periods.ToDictionary(days => days, days => SummarizeRequests(
                RequestedWithin(records, now, days), mappings, movies, episodes, plays, coverage, canMeasure, tvCurrent, states));
        }
        return new(movies, episodes, plays, requests, canMeasure, Current("Plex"), now, await missingTask, await removedTask, await goneTask, await waitingTask);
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
            snapshot.Waiting);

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
        var requests = await db.SeerRequestRecords.Where(r => r.CreatedAt >= start && r.CreatedAt <= now).ToListAsync();
        // Seer does not always give a title, so prefer the one Radarr or Sonarr has.
        var movies = await db.RadarrMovieRecords.ToListAsync();
        var movieTitles = movies.ToLookup(m => m.TmdbId, m => names.Of(m.Title, m.Year));
        var series = await db.SonarrSeriesRecords.ToListAsync();
        var showTitles = series.ToLookup(s => s.TvdbId, s => s.Title);
        foreach (var r in requests)
            r.Title = (r.MediaType == "movie" ? movieTitles[r.TmdbId ?? 0] : showTitles[r.TvdbId ?? 0]).FirstOrDefault() ?? r.Title;
        var details = BuildDetails(items, plays, requests, start, now, WaitingFor(requests, series, movies, await LoadMissingAsync()));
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
        var watched = plays.Where(p => p.PercentComplete >= 80 && byKey.ContainsKey(p.PlexKey))
            .GroupBy(p => (byKey[p.PlexKey].Title, byKey[p.PlexKey].IsEpisode))
            .Select(g => new ActivityTitle(g.Key.Title, g.Count(), g.Select(p => p.User).Distinct(StringComparer.OrdinalIgnoreCase).Count(), g.Max(p => p.WatchedAt), byKey[g.First().PlexKey].TitleKey))
            .OrderByDescending(t => t.Viewers).ThenByDescending(t => t.Items).ThenBy(t => t.Title).ToList();
        var viewers = plays.Where(p => !string.IsNullOrWhiteSpace(p.User))
            .GroupBy(p => p.User, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ActivityViewer(g.MaxBy(p => p.WatchedAt)!.Viewer, g.Count(p => p.PercentComplete >= 80), TimeSpan.FromSeconds(g.Sum(p => (long)p.Duration))))
            .OrderByDescending(v => v.Time).ToList();
        // The ones not fulfilled come first, as they explain the number above the list. The ones that wait for someone have their own list.
        var made = requests.Where(r => !IsWaiting(r)).OrderBy(r => IsFulfilled(r) ? 3 : states?.GetValueOrDefault(r) is Airing or NotReleased ? 2 : r.Status is 3 or 5 ? 1 : 0).ThenByDescending(r => r.CreatedAt)
            .Select(r => new ActivityRequest(r.Title, IsFulfilled(r) ? "Fulfilled" : states?.GetValueOrDefault(r) ?? r.Status switch
            {
                3 => "Declined",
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
        var movieFiles = await db.PlexMovieFileRecords.Where(f => !f.IsGone).Select(f => new MediaFile(f.FilePath, f.Size, true)).ToListAsync();
        var showFiles = await db.PlexEpisodeFileRecords.Where(f => !f.IsGone).Select(f => new MediaFile(f.FilePath, f.Size, false)).ToListAsync();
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

    private const string Airing = "Airing", NotReleased = "Not released", Missing = "Missing";

    private static bool IsFulfilled(SeerRequestRecord request) => request.Available && request.Status != 3;
    private static bool IsWaiting(SeerRequestRecord request) => request.Status is 1 or 4 && !IsFulfilled(request);

    /// <summary>
    /// What approved requests wait for, when that is known. One is airing when a season of it gets more episodes, none that is out is
    /// missing, and none is still without files.
    /// </summary>
    public static Dictionary<SeerRequestRecord, string> WaitingFor(IEnumerable<SeerRequestRecord> requests, IEnumerable<SonarrSeriesRecord> series,
        IEnumerable<RadarrMovieRecord> movies, IReadOnlyCollection<MissingFile> missing)
    {
        static HashSet<int> Seasons(string? numbers) => [.. (numbers ?? "").Split(',').Select(n => int.TryParse(n, out var season) ? season : -1).Where(n => n >= 0)];
        var shows = series.Where(s => s.TvdbId > 0 && s.Monitored).ToLookup(s => s.TvdbId);
        var films = movies.Where(m => m.TmdbId > 0 && m.Monitored).ToLookup(m => m.TmdbId);
        var missingMovies = missing.Where(m => m.Episodes.Count == 0).Select(m => m.Id).ToHashSet();
        var missingSeasons = missing.SelectMany(m => m.Episodes.Select(e => (m.Id, e.Season))).ToHashSet();

        string? Reason(SeerRequestRecord r)
        {
            if (r.MediaType == "movie")
            {
                var found = films[r.TmdbId ?? 0].ToList();
                return found.Count == 0 ? null : missingMovies.Contains(r.TmdbId!.Value) ? Missing
                    : found.All(m => m.FilePath == null && m.Status is "tba" or "announced" or "inCinemas") ? NotReleased : null;
            }
            var asked = Seasons(r.RequestedSeasons);
            if (asked.Any(season => missingSeasons.Contains((r.TvdbId ?? 0, season)))) return Missing;
            return shows[r.TvdbId ?? 0].Any(s => asked.Overlaps(Seasons(s.AiringSeasons)) && !asked.Overlaps(Seasons(s.EmptySeasons))) ? Airing : null;
        }
        return requests.Where(r => r.Status == 2 && !IsFulfilled(r)).Select(r => (Request: r, Reason: Reason(r)))
            .Where(x => x.Reason != null).ToDictionary(x => x.Request, x => x.Reason!);
    }

    public static Requests SummarizeRequests(List<SeerRequestRecord> records, List<UserMapping> mappings,
        List<LibraryItem> movies, List<LibraryItem> episodes, ILookup<string, TautulliHistoryRecord> plays,
        ILookup<(int, int), int> coverage, bool canMeasure, bool tvCurrent, Dictionary<SeerRequestRecord, string>? states = null)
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
        return new(records.Count, available.Count, times.Count == 0 ? null : times.Average(), times.Count, completed, known, unmapped, records.Count(r => states?.GetValueOrDefault(r) == Airing), records.Count(r => states?.GetValueOrDefault(r) == NotReleased), records.Count(IsWaiting));
    }
}

public static class DashboardFilter
{
    public static bool Includes(MatchedMediaEntry m, string? filter) =>
        Includes(m.Status, m.IsDownloaded, m.DeletionScore, m.IsPolicyProtected, m.IsSuggestedFavorite, m.IsDeletionPausedDueToStaleSync, m.RetentionPolicy == RetentionPolicyType.Delete, m.ShouldUnmonitor, m.DeletionLevel, m.DeletionRule, filter);

    public static bool Includes(TitleSummary m, string? filter) =>
        Includes(m.Status, m.IsDownloaded, m.DeletionScore, m.IsPolicyProtected, m.IsSuggestedFavorite, m.IsDeletionPausedDueToStaleSync, m.RetentionPolicy == RetentionPolicyType.Delete, m.ShouldUnmonitor, m.DeletionLevel, m.DeletionRule, filter);

    /// <summary>The list with every title of one status, such as "plex-only".</summary>
    public static string ListOf(MatchStatus status) => status switch
    {
        MatchStatus.AllThreeRadarr => "plex-radarr-qbit",
        MatchStatus.AllThreeSonarr => "plex-sonarr-qbit",
        MatchStatus.PlexAndRadarr => "plex-radarr",
        MatchStatus.PlexAndSonarr => "plex-sonarr",
        MatchStatus.PlexAndQbit => "missing-arr",
        MatchStatus.RadarrAndQbit => "radarr-qbit",
        MatchStatus.SonarrAndQbit => "sonarr-qbit",
        MatchStatus.PlexOnly => "plex-only",
        MatchStatus.RadarrOnly => "radarr-only",
        MatchStatus.SonarrOnly => "sonarr-only",
        MatchStatus.QbitOnly => "torrent-only",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static bool Includes(MatchStatus status, bool isDownloaded, int deletionScore, bool isPolicyProtected, bool isSuggestedFavorite, bool isDeletionPaused, bool isMarked, bool shouldUnmonitor, DeletionPriority level, string rule, string? filter) => filter switch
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
        "plex-radarr-qbit" => status == MatchStatus.AllThreeRadarr,
        "plex-sonarr-qbit" => status == MatchStatus.AllThreeSonarr,
        "plex-radarr" => status == MatchStatus.PlexAndRadarr,
        "plex-sonarr" => status == MatchStatus.PlexAndSonarr,
        "radarr-qbit" => status == MatchStatus.RadarrAndQbit,
        "sonarr-qbit" => status == MatchStatus.SonarrAndQbit,
        "radarr-only" => status == MatchStatus.RadarrOnly,
        "sonarr-only" => status == MatchStatus.SonarrOnly,
        "recommended" => deletionScore >= 60 && !isMarked,
        "weaker" => level != DeletionPriority.None && deletionScore < 60 && !isMarked,
        "marked" => isMarked,
        "unmonitor" => shouldUnmonitor,
        "seeding" => rule == DeletionRuleService.SeedingRule,
        "protected" => isPolicyProtected,
        "favorites" => isSuggestedFavorite && !isPolicyProtected && !isDeletionPaused,
        _ => true
    };

    public static long Savings(IEnumerable<MatchedMediaEntry> entries) => entries
        .Where(e => Includes(e, "recommended") && !e.IsPolicyProtected && !e.IsSeeding)
        .Sum(e => e.VerifiedBytes ?? 0);
}

/// <summary>One line of the cleanup list: a movie, a download, a whole show, or a season that was marked on its own.</summary>
public sealed record CleanupItem(TitleSummary Row, List<TitleSummary> Parts)
{
    public long Size => Parts.Sum(p => p.VerifiedBytes ?? 0);
    public int Score => Parts.Max(p => p.DeletionScore);
    /// <summary>How sure the suggestion is.</summary>
    public DeletionPriority Level => Parts.MaxBy(p => p.DeletionScore)!.DeletionLevel;
    /// <summary>What to mark: files that come later are not part of it, unlike the seasons of a show.</summary>
    public List<TitleSummary> MarkRows => Row.IsWholeShow ? [Row] : Parts;
    /// <summary>What to keep: the title when all of it is here, so that a better file later is kept too.</summary>
    public List<TitleSummary> KeepRows => Row.IsVersion ? Parts : [Row];
    /// <summary>A file of a movie that has others too also says which one it is.</summary>
    public string Name => Parts.Count == 1 && Row.IsVersion ? $"{Row.Title} · {MediaQuality.OfFile(Row.FileName)}" : Row.Title;
    public int Versions => Row.IsWholeShow ? 0 : Parts.Count;
    public int Seasons => Row.IsWholeShow ? Parts.Where(p => p.IsSeasonGroup).Select(p => p.SeasonNumber).Distinct().Count() : 0;
    /// <summary>The longest one also warns that the title may be downloaded again.</summary>
    public string? Reason => Parts.Select(p => p.TopDeletionReason).MaxBy(r => r?.Length ?? 0);
    /// <summary>The reason without its asides. It always keeps when it was, without saying that this is the last play.</summary>
    public string? ShortReason => Reason is { } reason
        ? System.Text.RegularExpressions.Regex.Replace(reason.Split(" · ", 2)[0], @", (?:\d+ started|added before that)(?=,|$)", "").Replace(", last played ", ", ") : null;
    /// <summary>What protects it now, if anything does.</summary>
    public string? HeldBy => Parts.FirstOrDefault(p => p.DeletionScore == 0 && p.DeletionRule != "")?.DeletionRule;

    /// <summary>Joins the seasons of a show when all of them are in <paramref name="rows"/>.</summary>
    public static List<CleanupItem> Group(IEnumerable<TitleSummary> rows, IEnumerable<TitleSummary> all)
    {
        var parts = all.Where(m => m.TotalSize > 0 && RetentionPolicyService.IsShowKey(m.StableKey))
            .GroupBy(m => m.StableKey).ToDictionary(g => g.Key, g => g.Count());
        var files = all.Where(m => m.TotalSize > 0 && RetentionPolicyService.IsMovieKey(m.StableKey))
            .GroupBy(m => m.StableKey).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Count());
        return rows.GroupBy(m => m.StableKey).SelectMany(g => parts.TryGetValue(g.Key, out var count) && count == g.Count()
                ? [Show(g.ToList())]
                : files.TryGetValue(g.Key, out var versions) ? [Movie(g.ToList(), versions)]
                : g.Select(m => new CleanupItem(m, [m])))
            .OrderByDescending(i => i.Score).ThenByDescending(i => i.Size).ToList();
    }

    /// <summary>Ranks rows for the Cleanup table: suggested titles first, then by the score that shows, then by the space the whole title frees. The rows of a title stay together.</summary>
    public static void Rank(IEnumerable<MatchedMediaEntry> entries)
    {
        var rank = 0;
        foreach (var entry in entries
            .GroupBy(e => TitleRow.KeyOf(RetentionPolicyService.Keys(e).First(), e.RetentionPolicy, e.IsPolicyProtected, e.DeletionLevel, e.TotalSize, e))
            .OrderByDescending(g => g.Max(e => e.DeletionScore)).ThenByDescending(g => g.Max(e => e.ShownScore))
            .ThenByDescending(g => g.Sum(e => e.VerifiedBytes ?? 0)).ThenByDescending(g => g.Sum(e => e.TotalSize))
            .SelectMany(g => g.OrderBy(e => e.SeasonNumber ?? e.PlexEpisode?.SeasonNumber)))
            entry.CleanupRank = rank++;
    }

    private static CleanupItem Movie(List<TitleSummary> parts, int versions)
    {
        foreach (var part in parts) part.IsVersion = true;
        return parts.Count == 1 ? new(parts[0], parts) : new(new TitleSummary
        {
            Id = parts[0].Id, FileName = parts[0].FileName, Title = parts[0].Title, StableKey = parts[0].StableKey, IsVersion = parts.Count < versions
        }, parts);
    }

    private static CleanupItem Show(List<TitleSummary> parts)
    {
        var name = (parts.FirstOrDefault(p => p.IsSeasonGroup) ?? parts[0]).FileName;
        return new(new TitleSummary
        {
            Id = parts[0].Id,
            FileName = System.Text.RegularExpressions.Regex.Replace(name, @" - Season \d+$", ""),
            StableKey = parts[0].StableKey,
            IsWholeShow = true
        }, parts);
    }
}

/// <summary>A continuing show, and how much of its latest season someone watched.</summary>
/// <param name="Skipped">Sonarr waits for a later season, so this one would be missing in between.</param>
public sealed record UnmonitoredSeasons(int First, int Last, bool Skipped)
{
    public string Name => First == Last ? $"Season {First}" : $"Seasons {First}–{Last}";
}

/// <param name="SeasonSize">What an average season on the disk takes, so about what the next one will.</param>
/// <param name="NextAirs">When the season that Sonarr waits for airs, when that is known. In the past when nothing is to come.</param>
public sealed record MonitoringItem(string Title, SonarrSeriesRecord? Series, SeasonInterest? Interest, string? RequestedBy, long SeasonSize, DateTime? NextAirs = null)
{
    /// <summary>The first title of the show.</summary>
    public int TitleId { get; init; }

    /// <summary>When it has to be stopped, or else when someone last played it, and what that saves.</summary>
    public string When => string.Join(" · ", new[]
    {
        NextAirs is { } airs ? FormattingHelper.FormatAirs(airs) : LastPlayed,
        SeasonSize > 0 ? $"{FormattingHelper.FormatSize(SeasonSize)} per season" : null
    }.OfType<string>());

    /// <summary>How much of the latest season was watched.</summary>
    public string Progress => Interest == null ? "Never played" : $"S{Interest.Season:00} · {Interest.Completed}/{Interest.Total} watched";
    /// <summary>When someone last played the show, unless <see cref="Progress"/> says that nobody did.</summary>
    public string? LastPlayed => Interest == null ? null : Interest.LastWatched is { } last ? $"played {FormattingHelper.FormatAgo(last)}" : "never played";

    public string Reason => string.Join(" · ", new[]
    {
        Interest == null ? null : $"Season {Interest.Season}: {Interest.Completed} of {Interest.Total} watched{(Interest.User != null ? $" by {Interest.User}" : "")}",
        Interest?.LastWatched is { } last ? $"show last played {FormattingHelper.FormatAgo(last)}" : RequestedBy != null ? $"never played, requested by {RequestedBy}" : "never played"
    }.OfType<string>());

    /// <summary>Shows to stop: nobody finished the latest season. The one that airs first is first, so it is stopped in time.
    /// Then those that wait for a season without a date to come, and then the largest.</summary>
    /// <param name="airs">From <see cref="DashboardInsights.LoadNextAiringAsync"/>.</param>
    public static List<MonitoringItem> ToStop(IEnumerable<MatchedMediaEntry> entries, DateTime now, IReadOnlyDictionary<int, DateTime>? airs = null) =>
        InOrder(entries.Where(e => e.ShouldUnmonitor).GroupBy(Key).Select(show => Create([.. show], now, airs)), now);

    internal static List<MonitoringItem> InOrder(IEnumerable<MonitoringItem> toStop, DateTime now) =>
        [.. toStop.OrderBy(i => i.NextAirs >= now ? i.NextAirs : DateTime.MaxValue).ThenByDescending(i => !string.IsNullOrEmpty(i.Series?.EmptySeasons)).ThenByDescending(i => i.SeasonSize)];

    /// <summary>Shows that someone keeps up with, while their next season is not downloaded. The last watched first.</summary>
    public static List<MonitoringItem> ToStart(IEnumerable<MatchedMediaEntry> entries, DateTime now) =>
        [.. entries.GroupBy(Key).Where(show =>
            {
                var series = SeriesOf(show).ToList();
                return series.Any(s => s.IsContinuing) && !series.Any(s => s.WillDownloadMore)
                    && !show.Any(e => e.RetentionPolicy is RetentionPolicyType.Delete or RetentionPolicyType.Disposable);
            })
            .Select(show => Create([.. show], now)).Where(i => i.Interest is { IsFinished: true }).OrderByDescending(i => i.Interest!.LastWatched)];

    /// <summary>The first date to come. Without one the last that passed: an old season that was never found says nothing about the next.</summary>
    public static DateTime? NextOf(IEnumerable<DateTime> dates, DateTime now)
    {
        var all = dates.Order().Select(d => (DateTime?)d).ToList();
        return all.Find(d => d >= now) ?? all.LastOrDefault();
    }

    private static string? Key(MatchedMediaEntry entry) => RetentionPolicyService.Keys(entry).FirstOrDefault();

    public static IEnumerable<SonarrSeriesRecord> SeriesOf(IEnumerable<MatchedMediaEntry> show) =>
        show.SelectMany(e => e.GroupedEntries.Append(e)).Select(e => e.SonarrSeries ?? e.SonarrEpisode?.Series).OfType<SonarrSeriesRecord>();

    private static MonitoringItem Create(List<MatchedMediaEntry> show, DateTime now, IReadOnlyDictionary<int, DateTime>? airs = null)
    {
        // Specials are not a season to compare with.
        var seasons = show.Where(e => e.TotalSize > 0 && TitleRow.SeasonOf(e) is > 0).GroupBy(TitleRow.SeasonOf).ToList();
        DateTime? next = airs == null ? null : NextOf(SeriesOf(show).Where(s => airs.ContainsKey(s.Id)).Select(s => airs[s.Id]), now);
        var series = SeriesOf(show).OrderByDescending(s => s.WillDownloadMore && !s.OnlyAiring).ThenByDescending(s => s.WillDownloadMore).ThenByDescending(s => s.IsContinuing).FirstOrDefault();
        return new(series?.Title ?? show[0].FileName, series, SeasonInterest.For(show, now),
            show.Select(e => e.SeerRequest).OfType<SeerRequestRecord>().MaxBy(r => r.CreatedAt)?.RequestedByUsername,
            seasons.Count == 0 ? 0 : seasons.Sum(s => s.Sum(e => e.TotalSize)) / seasons.Count, next) { TitleId = show[0].Id };
    }
}

public sealed class DashboardPanel(string name, Func<Task> load)
{
    public string Name => name;
    public bool Ready { get; private set; }
    /// <summary>It loaded once, so there is something to show while it refreshes.</summary>
    public bool Loaded { get; private set; }
    public bool Busy { get; private set; }
    public Exception? Error { get; private set; }
    public async Task RefreshAsync()
    {
        if (Busy) return;
        Busy = true;
        Error = null;
        Ready = false;
        try { await load(); Ready = Loaded = true; }
        catch (Exception ex) { Error = ex; }
        finally { Busy = false; }
    }
}
