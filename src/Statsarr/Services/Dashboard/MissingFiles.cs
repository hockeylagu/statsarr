using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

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
        return FormattingHelper.MoviesAndEpisodes(missing.Count(m => m.Episodes.Count == 0), missing.Sum(m => m.Episodes.Count));
    }
}

/// <summary>A file that Plex still lists, although it is gone from the disk.</summary>
/// <param name="What">Which one it is: its quality, or its episode.</param>
/// <param name="Copy">The same file in another folder, such as the download it came from.</param>
/// <param name="CopyBytes">What deleting that copy frees. 0 while a torrent uses it.</param>
/// <param name="Episodes">0 for a movie.</param>
/// <param name="ReplacedAt">When Radarr or Sonarr replaced it with another file.</param>
public record GoneFile(string Title, string What, string Path, long Size, string? Key, string TitleKey, string? Copy = null, long CopyBytes = 0, bool CopySeeds = false, int? Season = null, int Episodes = 0, DateTime? ReplacedAt = null)
{
    /// <summary>Its folder, with the one above it.</summary>
    public string? CopyFolder => Copy == null ? null : string.Join('/', Copy.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)[..^1].TakeLast(2));

    public static string Summary(IReadOnlyCollection<GoneFile> gone) => FormattingHelper.MoviesAndEpisodes(gone.Count(g => g.Episodes == 0), gone.Sum(g => g.Episodes));
}

/// <summary>A title that is gone from Radarr, Sonarr or Seer.</summary>
/// <param name="From">The instances it is gone from, and Seer.</param>
/// <param name="HadFiles">Null when only its request is gone.</param>
/// <param name="InLibrary">Another app still has it.</param>
public record RemovedTitle(string Title, List<string> From, bool? HadFiles, string? RequestedBy, DateTime LastSeenAt, DateTime RemovedAt, string? Key, bool InLibrary)
{
    /// <summary>Those of a period, without what was cleaned up in it, because that list has them already.</summary>
    public static IEnumerable<RemovedTitle> Since(IEnumerable<RemovedTitle> titles, DateTime start, IEnumerable<CleanedTitle> cleaned)
    {
        var keys = cleaned.Select(c => c.Key).ToHashSet();
        return titles.Where(t => t.RemovedAt >= start && (t.Key == null || !keys.Contains(t.Key)));
    }
}

/// <summary>Files that take space again because they aren't hardlinks to <see cref="Original"/>.</summary>
public record MissingHardlink(string Original, List<string> Copies, long Size);

/// <summary>Files and titles that are not where they should be: not downloaded, gone, or there twice.</summary>
public class MissingFiles(IDbContextFactory<AppDbContext> factory)
{
    /// <summary>What Radarr and Sonarr should have by now, newest first. The first day is left out, because a download takes a while.</summary>
    public async Task<List<MissingFile>> LoadMissingAsync()
    {
        var before = DateTime.UtcNow.AddDays(-1);
        var links = await AppLinkService.LoadAsync(factory);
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
            .. movies.Select(m => new GoneFile(names.Of(m.Title, m.Year), MediaQuality.Of(new MatchedMediaEntry { FileName = TitlePath.NameOf(m.FilePath), PlexFile = new() { Resolution = m.Resolution } }),
                m.FilePath, m.Size, m.TmdbId > 0 ? $"tmdb:{m.TmdbId}" : null, m.PlexKey)),
            // One file can hold several episodes.
            .. episodes.GroupBy(e => e.FilePath).Select(g => (First: g.OrderBy(e => e.EpisodeNumber).First(), Numbers: g.Select(e => e.EpisodeNumber).Distinct().Order().ToList()))
                .Select(g => new GoneFile(g.First.Title, $"S{g.First.SeasonNumber:00}" + string.Concat(g.Numbers.Select(n => $"E{n:00}")),
                    g.First.FilePath, g.First.Size, g.First.TvdbId > 0 ? $"tvdb:{g.First.TvdbId}" : null, g.First.PlexKey, Season: g.First.SeasonNumber, Episodes: g.Numbers.Count))
        ];

        var keys = gone.Select(g => g.Key).OfType<string>().ToHashSet();
        var replaced = (await db.RadarrHistoryRecords.Where(h => h.DeleteReason == ArrHistory.Upgrade && h.RadarrMovieRecord != null).Select(h => new { Key = "tmdb:" + h.RadarrMovieRecord!.TmdbId, h.SourcePath, h.Date }).Where(h => keys.Contains(h.Key)).ToListAsync())
            .Concat(await db.SonarrHistoryRecords.Where(h => h.DeleteReason == ArrHistory.Upgrade && h.EpisodeRecord != null).Select(h => new { Key = "tvdb:" + h.EpisodeRecord!.Series!.TvdbId, h.SourcePath, h.Date }).Where(h => keys.Contains(h.Key)).ToListAsync())
            .ToLookup(h => ((string?)h.Key, TitlePath.NameOf(h.SourcePath)), h => (DateTime?)h.Date);
        gone = [.. gone.Select(g => g with { ReplacedAt = replaced[(g.Key, TitlePath.NameOf(g.Path))].Max() })];

        var sizes = gone.Select(g => g.Size).Distinct().ToList();
        var copies = (await db.FileRecords.Where(f => sizes.Contains(f.Size) && f.LastScanned != FileRecord.Gone).ToListAsync()).ToLookup(f => (TitlePath.NameOf(f.FilePath), f.Size));
        var seeding = (await (from f in db.TorrentFileRecords.Where(f => sizes.Contains(f.Size))
                join t in db.TorrentRecords on f.TorrentRecordId equals t.Id
                select new { f.Name, f.Size, Torrent = t }).ToListAsync())
            .Where(f => f.Torrent.IsInUse).Select(f => (TitlePath.NameOf(f.Name), f.Size)).ToHashSet();
        return gone.Select(g =>
        {
            var name = (TitlePath.NameOf(g.Path), g.Size);
            var found = copies[name].OrderBy(f => f.FilePath, StringComparer.Ordinal).ToList();
            if (found.Count == 0) return g;
            var seeds = seeding.Contains(name);
            // Space that another path still uses is not freed.
            var bytes = seeds ? 0 : found.Where(f => f.Identity != null).GroupBy(f => f.Identity).Where(same => same.Count() >= same.Max(f => f.HardlinkCount)).Sum(same => same.First().Allocated);
            return g with { Copy = found[0].FilePath, CopyBytes = bytes, CopySeeds = seeds };
        }).OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.What, StringComparer.Ordinal).ToList();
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

    /// <summary>What the last scan found, largest first.</summary>
    /// <param name="without">Paths to leave out, also when others are copies of it.</param>
    public async Task<List<MissingHardlink>> LoadMissingHardlinksAsync(IReadOnlySet<string>? without = null)
    {
        using var db = await factory.CreateDbContextAsync();
        var copies = await db.FileRecords.AsNoTracking().Where(f => f.CopyOf != null && f.LastScanned != FileRecord.Gone
            && !db.FileRecords.Any(o => o.FilePath == f.CopyOf && o.LastScanned == FileRecord.Gone)).ToListAsync();
        if (without != null) copies.RemoveAll(f => without.Contains(f.FilePath) || without.Contains(f.CopyOf!));
        return copies.GroupBy(f => f.CopyOf!)
            .Select(g => new MissingHardlink(g.Key, g.Select(f => f.FilePath).Order(StringComparer.Ordinal).ToList(),
                // Paths that already share their space with each other count once.
                g.DistinctBy(f => f.Identity).Sum(f => f.Allocated)))
            .OrderByDescending(m => m.Size).ToList();
    }
}
