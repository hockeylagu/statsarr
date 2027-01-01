using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Who chose a download. Unknown when the history of the app doesn't say it.</summary>
public enum DownloadChoice { Unknown, Automatic, SearchedByHand, PickedByHand }

/// <summary>Where the files of a title came from, who wanted them and why.</summary>
/// <param name="What">The quality of a movie, or the episodes of a season.</param>
/// <param name="Reason">Null, like the date, for episodes that the history has no download of.</param>
/// <param name="Where">The indexer, or the qBittorrent it is in when the history has no indexer.</param>
/// <param name="RequestedBy">Who asked for it in Seer before it was there.</param>
public record FileOrigin(string What, DownloadReason? Reason, DownloadChoice Choice, string? Where, string? RequestedBy, DateTime? Latest)
{
    /// <summary>Such as "Requested by Alice, picked by hand". Null when nothing says it.</summary>
    public string? Who => (RequestedBy, Choice) switch
    {
        (null, DownloadChoice.Automatic) => "Automatic",
        (null, DownloadChoice.SearchedByHand) => "Searched by hand",
        (null, DownloadChoice.PickedByHand) => "Picked by hand",
        (null, _) => null,
        (_, DownloadChoice.SearchedByHand) => $"Requested by {RequestedBy}, searched by hand",
        (_, DownloadChoice.PickedByHand) => $"Requested by {RequestedBy}, picked by hand",
        _ => $"Requested by {RequestedBy}"
    };
}

/// <summary>Finds the download of each file that is there now, in the history of Radarr and Sonarr.</summary>
public class FileOrigins(IDbContextFactory<AppDbContext> factory, IUserMappingService users)
{
    /// <summary>The newest version or season first. Episodes of a season with the same answer are one line.</summary>
    public async Task<List<FileOrigin>> LoadAsync(IReadOnlyCollection<MatchedMediaEntry> rows)
    {
        var entries = rows.SelectMany(r => r.GroupedEntries.Append(r)).ToList();
        var movies = entries.Select(e => e.RadarrMovie).OfType<RadarrMovieRecord>().Where(m => m.FileId > 0).DistinctBy(m => m.Id).ToDictionary(m => m.Id);
        var episodes = entries.SelectMany(e => e.AdditionalSonarrEpisodes.Append(e.SonarrEpisode).Append(e.SonarrEpisode2)).OfType<SonarrEpisodeRecord>().Where(e => e.FileId > 0).DistinctBy(e => e.Id).ToDictionary(e => e.Id);
        if (movies.Count + episodes.Count == 0) return [];

        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var movieHistory = movies.Count == 0 ? [] : await db.RadarrHistoryRecords.Where(h => h.RadarrMovieRecordId != null && movies.Keys.Contains(h.RadarrMovieRecordId.Value) && h.Quality != null).ToListAsync();
        var episodeHistory = episodes.Count == 0 ? [] : await db.SonarrHistoryRecords.Where(h => h.SonarrEpisodeRecordId != null && episodes.Keys.Contains(h.SonarrEpisodeRecordId.Value) && h.Quality != null).ToListAsync();
        var tmdb = movies.Values.Select(m => (int?)m.TmdbId).Where(id => id > 0).ToHashSet();
        var tvdb = entries.Select(e => e.SonarrSeries ?? e.SonarrEpisode?.Series).OfType<SonarrSeriesRecord>().Select(s => (int?)s.TvdbId).Where(id => id > 0).ToHashSet();
        var requests = await db.SeerRequestRecords.Where(r => r.MediaType == "movie" ? tmdb.Contains(r.TmdbId) : tvdb.Contains(r.TvdbId)).OrderBy(r => r.CreatedAt).ToListAsync();
        var names = await NamesAsync(requests);
        var torrents = entries.Where(e => e.Torrent != null && e.TorrentFile != null).ToLookup(e => TitlePath.NameOf(e.TorrentFile!.Name), e => e.Torrent!, StringComparer.OrdinalIgnoreCase);
        var hashes = entries.SelectMany(e => e.AllTorrents).ToLookup(t => t.Hash, StringComparer.OrdinalIgnoreCase);
        var qbits = await db.QbittorrentInstances.ToDictionaryAsync(q => q.Id, q => q.Name);

        return
        [
            .. Current(movieHistory, h => h.RadarrMovieRecordId!.Value, id => movies[id].FileId)
                .Select(i => Of(i, null) with { What = MediaQuality.OfFile(i.Import.Quality!), Latest = i.Import.Date }).OrderByDescending(o => o.Latest),
            .. SeasonLines()
        ];

        IEnumerable<FileOrigin> SeasonLines()
        {
            var known = Current(episodeHistory, h => h.SonarrEpisodeRecordId!.Value, id => episodes[id].FileId).ToDictionary(i => i.Import.SonarrEpisodeRecordId!.Value);
            if (known.Count == 0) return [];
            var several = episodes.Values.DistinctBy(e => e.SeasonNumber).Count() > 1;
            // Without its name and date, an origin is the same for all episodes that came the same way.
            var unknown = new FileOrigin("", null, DownloadChoice.Unknown, null, null, null);
            return episodes.Values.ToLookup(e => (e.SeasonNumber, From: known.TryGetValue(e.Id, out var i) ? Of(i, e.SeasonNumber) : unknown))
                .OrderByDescending(g => g.Key.SeasonNumber).ThenBy(g => g.Min(e => e.EpisodeNumber))
                .Select(g => g.Key.From with
                {
                    What = (several ? $"{(g.Key.SeasonNumber == 0 ? "Specials" : $"Season {g.Key.SeasonNumber}")} · " : "") + FormattingHelper.Episodes(g.Select(e => e.EpisodeNumber)),
                    Latest = g.Where(e => known.ContainsKey(e.Id)).Max(e => (DateTime?)known[e.Id].Import.Date)
                });
        }

        FileOrigin Of<T>((T Import, DownloadReason Reason, IArrHistory? Grab) i, int? season) where T : IArrHistory
        {
            var request = i.Reason != DownloadReason.New ? null : requests.LastOrDefault(r => r.CreatedAt <= i.Import.Date
                && (season == null || string.IsNullOrEmpty(r.RequestedSeasons) || r.RequestedSeasons.Split(',', StringSplitOptions.TrimEntries).Contains($"{season}")));
            var where = i.Grab != null ? i.Grab.Indexer?.Replace(" (Prowlarr)", "")
                : hashes[i.Import.DownloadId ?? ""].Concat(torrents[TitlePath.NameOf(i.Import.SourcePath)]).FirstOrDefault() is { } torrent && qbits.TryGetValue(torrent.QbittorrentInstanceId, out var name) ? $"qBittorrent {name}" : null;
            return new("", i.Reason, ChoiceOf(i.Grab), string.IsNullOrEmpty(where) ? null : where, request == null ? null : names[request.Id], null);
        }
    }

    /// <summary>The import that gave each movie or episode the file it has now.</summary>
    private static IEnumerable<(T Import, DownloadReason Reason, IArrHistory? Grab)> Current<T>(List<T> history, Func<T, int> recordOf, Func<int, int?> fileOf) where T : IArrHistory
    {
        var grabs = history.Where(h => h.EventType == ArrHistory.Grabbed && h.DownloadId != null).ToLookup(h => (recordOf(h), h.DownloadId));
        return Download.Imports(history, h => recordOf(h), DateTime.MinValue).Where(i => i.Import.FileId == fileOf(recordOf(i.Import)))
            .GroupBy(i => recordOf(i.Import)).Select(g => g.MaxBy(i => i.Import.Date))
            .Select(i => (i.Import, i.Reason, (IArrHistory?)grabs[(recordOf(i.Import), i.Import.DownloadId)].MaxBy(h => h.Date)));
    }

    private static DownloadChoice ChoiceOf(IArrHistory? grab) => grab?.ReleaseSource switch
    {
        "Rss" or "ReleasePush" or "Search" => DownloadChoice.Automatic,
        "UserInvokedSearch" => DownloadChoice.SearchedByHand,
        "InteractiveSearch" => DownloadChoice.PickedByHand,
        _ => DownloadChoice.Unknown
    };

    private async Task<Dictionary<int, string>> NamesAsync(List<SeerRequestRecord> requests)
    {
        var names = new Dictionary<int, string>();
        if (requests.Count == 0) return names;
        var mappings = await users.GetMappingsAsync();
        foreach (var request in requests) names[request.Id] = await users.GetDisplayNameAsync(UserMapping.RequesterOf(mappings, request)) ?? request.RequestedByUsername;
        return names;
    }
}
