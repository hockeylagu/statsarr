using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public enum DownloadReason { New, BetterQuality, SeasonPack, Repack, BetterRelease }

/// <summary>A movie or episode that Radarr or Sonarr put in the library.</summary>
/// <param name="Item">The movie or episode, the same in each instance.</param>
/// <param name="ByHand">Someone added the download, because the app did not grab it itself.</param>
/// <param name="Quality">Null for an episode.</param>
public record Download(string Title, string? Key, string Item, bool IsMovie, DownloadReason Reason, bool ByHand, string? Quality, DateTime Date)
{
    /// <summary>Newest first. All of them come from the history of Radarr and Sonarr.</summary>
    public static async Task<List<Download>> LoadAsync(AppDbContext db, DateTime since)
    {
        // Events without a quality are from before it was stored, until the next sync reads them again.
        // The app deletes the file that an import replaces just before or after it, so look a little further back.
        var from = since - Apart;
        var movies = await db.RadarrHistoryRecords.AsNoTracking().Where(h => h.Date >= from && h.RadarrMovieRecordId != null && h.Quality != null && (h.EventType == ArrHistory.Imported || h.DeleteReason == ArrHistory.Upgrade)).ToListAsync();
        var episodes = await db.SonarrHistoryRecords.AsNoTracking().Where(h => h.Date >= from && h.SonarrEpisodeRecordId != null && h.Quality != null && (h.EventType == ArrHistory.Imported || h.DeleteReason == ArrHistory.Upgrade)).ToListAsync();
        if (movies.Count + episodes.Count == 0) return [];

        var movieGrabs = (await db.RadarrHistoryRecords.Where(h => h.EventType == ArrHistory.Grabbed && h.DownloadId != null).Select(h => new { h.RadarrInstanceId, h.DownloadId }).Distinct().ToListAsync()).Select(g => (g.RadarrInstanceId, g.DownloadId)).ToHashSet();
        var episodeGrabs = (await db.SonarrHistoryRecords.Where(h => h.EventType == ArrHistory.Grabbed && h.DownloadId != null).Select(h => new { h.SonarrInstanceId, h.DownloadId }).Distinct().ToListAsync()).Select(g => (g.SonarrInstanceId, g.DownloadId)).ToHashSet();
        var names = await MovieNames.LoadAsync(db);
        var movieOf = await db.RadarrMovieRecords.Select(m => new { m.Id, m.Title, m.Year, m.TmdbId }).ToDictionaryAsync(m => m.Id);
        var episodeOf = await db.SonarrHistoryRecords.Where(h => h.Date >= from && h.EventType == ArrHistory.Imported && h.EpisodeRecord != null)
            .Select(h => new { h.EpisodeRecord!.Id, h.EpisodeRecord.SeasonNumber, h.EpisodeRecord.EpisodeNumber, SeriesId = h.EpisodeRecord.Series!.Id, h.EpisodeRecord.Series.Title, h.EpisodeRecord.Series.TvdbId }).Distinct().ToDictionaryAsync(e => e.Id);

        return Imports(movies, h => h.RadarrMovieRecordId, since).Select(i =>
            {
                var movie = movieOf[i.Import.RadarrMovieRecordId!.Value];
                var key = movie.TmdbId > 0 ? $"tmdb:{movie.TmdbId}" : null;
                return new Download(names.Of(movie.Title, movie.Year), key, key ?? $"movie:{movie.Id}", true, i.Reason, !movieGrabs.Contains((i.Import.RadarrInstanceId, i.Import.DownloadId)),
                    i.Import.Quality == null ? null : MediaQuality.OfFile(i.Import.Quality), i.Import.Date);
            })
            .Concat(Imports(episodes, h => h.SonarrEpisodeRecordId, since).Select(i =>
            {
                var episode = episodeOf[i.Import.SonarrEpisodeRecordId!.Value];
                var key = episode.TvdbId > 0 ? $"tvdb:{episode.TvdbId}" : null;
                return new Download(episode.Title, key, $"{key ?? $"show:{episode.SeriesId}"}:{episode.SeasonNumber}:{episode.EpisodeNumber}", false, i.Reason,
                    !episodeGrabs.Contains((i.Import.SonarrInstanceId, i.Import.DownloadId)), null, i.Import.Date);
            }))
            .OrderByDescending(d => d.Date).ToList();
    }

    /// <summary>The newest download of each title, by its key.</summary>
    public static async Task<Dictionary<string, LatestDownload>> LatestAsync(AppDbContext db, CancellationToken ct = default)
    {
        // Only what says the reason, because this reads the whole history.
        var movies = await db.RadarrHistoryRecords.Where(h => h.RadarrMovieRecord!.TmdbId > 0 && (h.EventType == ArrHistory.Imported || h.DeleteReason == ArrHistory.Upgrade))
            .Select(h => new RadarrHistoryRecord { RadarrMovieRecordId = h.RadarrMovieRecordId, EventType = h.EventType, Date = h.Date, DeleteReason = h.DeleteReason, Quality = h.Quality, Revision = h.Revision }).ToListAsync(ct);
        var episodes = await db.SonarrHistoryRecords.Where(h => h.EpisodeRecord!.Series!.TvdbId > 0 && (h.EventType == ArrHistory.Imported || h.DeleteReason == ArrHistory.Upgrade))
            .Select(h => new SonarrHistoryRecord { SonarrEpisodeRecordId = h.SonarrEpisodeRecordId, EventType = h.EventType, Date = h.Date, DeleteReason = h.DeleteReason, Quality = h.Quality, Revision = h.Revision, IsPack = h.IsPack }).ToListAsync(ct);
        var movieKeys = await db.RadarrMovieRecords.Where(m => m.TmdbId > 0).Select(m => new { m.Id, m.TmdbId }).ToDictionaryAsync(m => m.Id, m => $"tmdb:{m.TmdbId}", ct);
        var showKeys = await db.SonarrEpisodeRecords.Where(e => e.Series!.TvdbId > 0).Select(e => new { e.Id, e.Series!.TvdbId }).ToDictionaryAsync(e => e.Id, e => $"tvdb:{e.TvdbId}", ct);

        return Newest(movies, h => h.RadarrMovieRecordId, movieKeys).Concat(Newest(episodes, h => h.SonarrEpisodeRecordId, showKeys)).ToDictionary();

        // An import without a quality is from before it was stored, so it can't say why.
        static IEnumerable<KeyValuePair<string, LatestDownload>> Newest<T>(List<T> history, Func<T, int?> recordOf, Dictionary<int, string> keys) where T : IArrHistory =>
            Imports(history, recordOf, DateTime.MinValue).GroupBy(i => keys[recordOf(i.Import)!.Value]).Select(g => (g.Key, Last: g.MaxBy(i => i.Import.Date)))
                .Select(t => KeyValuePair.Create(t.Key, new LatestDownload(t.Last.Import.Date, t.Last.Import.Quality == null ? null : t.Last.Reason)));
    }

    private static readonly TimeSpan Apart = TimeSpan.FromMinutes(1);

    /// <summary>The imports in a history, and why: the file that each one replaced was deleted beside it.</summary>
    internal static IEnumerable<(T Import, DownloadReason Reason)> Imports<T>(List<T> history, Func<T, int?> recordOf, DateTime since) where T : IArrHistory
    {
        var replaced = history.Where(h => h.DeleteReason == ArrHistory.Upgrade).ToLookup(recordOf);
        return history.Where(h => h.EventType == ArrHistory.Imported && h.Date >= since)
            .Select(h => (h, ReasonOf(h, replaced[recordOf(h)].Where(old => (old.Date - h.Date).Duration() <= Apart).MinBy(old => (old.Date - h.Date).Duration()))));
    }

    public static string TextOf(DownloadReason reason) => reason switch
    {
        DownloadReason.BetterQuality => "better quality",
        DownloadReason.SeasonPack => "season pack",
        DownloadReason.Repack => "repack",
        DownloadReason.BetterRelease => "better release",
        _ => "new"
    };

    /// <summary>More than one can fit. The first says the most.</summary>
    private static DownloadReason ReasonOf(IArrHistory now, IArrHistory? old) =>
        old == null ? DownloadReason.New
        : now.Quality != old.Quality ? DownloadReason.BetterQuality
        : now.IsPack && !old.IsPack ? DownloadReason.SeasonPack
        : now.Revision > old.Revision ? DownloadReason.Repack
        : DownloadReason.BetterRelease;

    /// <summary>Such as "2 movies · 5 episodes". One that was downloaded more than once counts once.</summary>
    public static string Summary(IEnumerable<Download> downloads)
    {
        var items = downloads.DistinctBy(d => d.Item).ToList();
        return FormattingHelper.MoviesAndEpisodes(items.Count(d => d.IsMovie), items.Count(d => !d.IsMovie));
    }
}

/// <summary>When a title last got a file from Radarr or Sonarr, and why. The reason is null when the history doesn't say it.</summary>
public record LatestDownload(DateTime Date, DownloadReason? Reason);

/// <summary>One line for all the downloads of a title with the same reason.</summary>
/// <param name="What">The quality of a movie, or how many episodes.</param>
public record DownloadedTitle(string Title, string? Key, string? What, DownloadReason Reason, bool ByHand, DateTime Latest)
{
    public static List<DownloadedTitle> From(IEnumerable<Download> downloads) => downloads.GroupBy(d => (d.Key, d.Title, d.IsMovie, d.Reason, d.ByHand))
        .Select(g => new DownloadedTitle(g.Key.Title, g.Key.Key,
            g.Key.IsMovie ? string.Join(", ", g.Select(d => d.Quality).OfType<string>().Distinct()) is { Length: > 0 } quality ? quality : null : FormattingHelper.Count(g.DistinctBy(d => d.Item).Count(), "episode"),
            g.Key.Reason, g.Key.ByHand, g.Max(d => d.Date)))
        .OrderByDescending(t => t.Latest).ToList();

    public string Why => Download.TextOf(Reason) + (ByHand ? " · added by hand" : "");
}
