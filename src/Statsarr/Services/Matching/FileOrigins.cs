using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Who chose a download. Unknown for an old one that the app didn't say it of.</summary>
public enum DownloadChoice { Unknown, Automatic, SearchedByHand, PickedByHand, AddedByHand }

/// <summary>Where the files of a title came from, who wanted them and why.</summary>
/// <param name="What">The quality of a movie, or the season with its episodes.</param>
/// <param name="Where">The indexer, or the qBittorrent that someone added it to.</param>
/// <param name="RequestedBy">Who asked for it in Seer before it was there.</param>
public record FileOrigin(string What, DownloadReason Reason, DownloadChoice Choice, string? Where, string? RequestedBy, DateTime Latest)
{
    /// <summary>Such as "new · requested by Alice · Indexer".</summary>
    public string Text => string.Join(" · ", new[]
    {
        Download.TextOf(Reason),
        RequestedBy == null ? null : $"requested by {RequestedBy}",
        Choice switch
        {
            DownloadChoice.Automatic => RequestedBy == null ? "automatic" : null,
            DownloadChoice.SearchedByHand => "searched by hand",
            DownloadChoice.PickedByHand => "picked by hand",
            DownloadChoice.AddedByHand => "added by hand",
            _ => null
        },
        Where
    }.OfType<string>());
}

/// <summary>Finds the download of each file that is there now, in the history of Radarr and Sonarr.</summary>
public class FileOrigins(IDbContextFactory<AppDbContext> factory, IUserMappingService users)
{
    /// <summary>The newest download or season first. Files with the same answer are one line.</summary>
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
                .Select(i => (What: MediaQuality.OfFile(i.Import.Quality!), From: Of(i, null), i.Import.Date))
                .GroupBy(f => (f.What, f.From)).Select(g => Line(g.Key.What, g.Key.From, g.Max(f => f.Date))).OrderByDescending(o => o.Latest),
            .. Current(episodeHistory, h => h.SonarrEpisodeRecordId!.Value, id => episodes[id].FileId)
                .Select(i => (Episode: episodes[i.Import.SonarrEpisodeRecordId!.Value], From: Of(i, episodes[i.Import.SonarrEpisodeRecordId!.Value].SeasonNumber), i.Import.Date))
                .GroupBy(f => (f.Episode.SeasonNumber, f.From)).OrderByDescending(g => g.Key.SeasonNumber).ThenByDescending(g => g.Max(f => f.Date))
                .Select(g => Line($"{(g.Key.SeasonNumber == 0 ? "Specials" : $"Season {g.Key.SeasonNumber}")} · {FormattingHelper.Count(g.DistinctBy(f => f.Episode.EpisodeNumber).Count(), "episode")}", g.Key.From, g.Max(f => f.Date)))
        ];

        static FileOrigin Line(string what, (DownloadReason Reason, DownloadChoice Choice, string? Where, string? RequestedBy) from, DateTime latest) =>
            new(what, from.Reason, from.Choice, from.Where, from.RequestedBy, latest);

        (DownloadReason, DownloadChoice, string?, string?) Of<T>((T Import, DownloadReason Reason, IArrHistory? Grab) i, int? season) where T : IArrHistory
        {
            var request = i.Reason != DownloadReason.New ? null : requests.LastOrDefault(r => r.CreatedAt <= i.Import.Date
                && (season == null || string.IsNullOrEmpty(r.RequestedSeasons) || r.RequestedSeasons.Split(',', StringSplitOptions.TrimEntries).Contains($"{season}")));
            var where = i.Grab != null ? i.Grab.Indexer?.Replace(" (Prowlarr)", "")
                : hashes[i.Import.DownloadId ?? ""].Concat(torrents[TitlePath.NameOf(i.Import.SourcePath)]).FirstOrDefault() is { } torrent && qbits.TryGetValue(torrent.QbittorrentInstanceId, out var name) ? $"qBittorrent {name}" : null;
            return (i.Reason, ChoiceOf(i.Grab), string.IsNullOrEmpty(where) ? null : where, request == null ? null : names[request.Id]);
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

    private static DownloadChoice ChoiceOf(IArrHistory? grab) => grab == null ? DownloadChoice.AddedByHand : grab.ReleaseSource switch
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
