using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>How a download was chosen. Unknown when the history of the app doesn't say it. A search can be from a person or from another app, such as Seer.</summary>
public enum DownloadChoice { Unknown, Automatic, Searched, PickedByHand }

/// <summary>Where the files of a title came from, how they were chosen and why.</summary>
/// <param name="What">The quality of a movie, or the episodes of a season.</param>
/// <param name="Reason">Null when the history has no download of it.</param>
/// <param name="Where">The indexer, or the qBittorrent it is in when the history has no indexer.</param>
/// <param name="Latest">When it was downloaded, or else when it was added. Null when nothing says it.</param>
public record FileOrigin(string What, DownloadReason? Reason, DownloadChoice Choice, string? Where, DateTime? Latest)
{
    /// <summary>Null when nothing says it.</summary>
    public string? How => Choice switch
    {
        DownloadChoice.Automatic => "Automatic",
        DownloadChoice.Searched => "Searched",
        DownloadChoice.PickedByHand => "Picked by hand",
        _ => null
    };

    /// <summary>What Radarr or Sonarr called each download. Empty when it did not grab them itself.</summary>
    public IReadOnlyList<string> Releases { get; init; } = [];
}

/// <summary>Finds the download of each file that is there now, in the history of Radarr and Sonarr.</summary>
public class FileOrigins(IDbContextFactory<AppDbContext> factory)
{
    /// <summary>The newest version or season first. Episodes of a season with the same answer are one line, and so are whole seasons that came together.</summary>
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
        var torrents = entries.Where(e => e.Torrent != null && e.TorrentFile != null).ToLookup(e => TitlePath.NameOf(e.TorrentFile!.Name), e => e.Torrent!, StringComparer.OrdinalIgnoreCase);
        var hashes = entries.SelectMany(e => e.AllTorrents).ToLookup(t => t.Hash, StringComparer.OrdinalIgnoreCase);
        var qbits = await db.QbittorrentInstances.ToDictionaryAsync(q => q.Id, q => q.Name);

        return [.. MovieLines().OrderByDescending(o => o.Latest), .. SeasonLines()];

        IEnumerable<FileOrigin> MovieLines()
        {
            var known = Current(movieHistory, h => h.RadarrMovieRecordId!.Value, id => movies[id].FileId).ToList();
            var others = entries.Where(e => e.RadarrMovie is { } movie && movies.ContainsKey(movie.Id) && known.All(i => i.Import.RadarrMovieRecordId != movie.Id) && e.AddedDate != null).DistinctBy(e => e.RadarrMovie!.Id);
            return known.Select(i => Of(i) with { What = MediaQuality.OfFile(i.Import.Quality!), Latest = i.Import.Date, Releases = ReleasesOf([i.Grab]) })
                .Concat(others.Select(e => new FileOrigin(MediaFiles.Of(e)?.Quality ?? "File", null, DownloadChoice.Unknown, null, e.AddedDate)));
        }

        IEnumerable<FileOrigin> SeasonLines()
        {
            var known = Current(episodeHistory, h => h.SonarrEpisodeRecordId!.Value, id => episodes[id].FileId).ToDictionary(i => i.Import.SonarrEpisodeRecordId!.Value);
            var added = entries.SelectMany(e => e.AdditionalSonarrEpisodes.Append(e.SonarrEpisode).Append(e.SonarrEpisode2).OfType<SonarrEpisodeRecord>().Select(s => (s.Id, e.AddedDate)))
                .DistinctBy(e => e.Id).ToDictionary(e => e.Id, e => e.AddedDate);
            if (known.Count == 0 && added.Values.All(d => d == null)) return [];
            var several = episodes.Values.DistinctBy(e => e.SeasonNumber).Count() > 1;
            // Without its name and date, an origin is the same for all episodes that came the same way.
            var unknown = new FileOrigin("", null, DownloadChoice.Unknown, null, null);
            var lines = episodes.Values.GroupBy(e => (e.SeasonNumber, From: known.TryGetValue(e.Id, out var i) ? Of(i) : unknown))
                .OrderByDescending(g => g.Key.SeasonNumber).ThenBy(g => g.Min(e => e.EpisodeNumber))
                .Select(g => (Season: g.Key.SeasonNumber, g.Key.From, Episodes: g.OrderBy(e => e.EpisodeNumber).ToList(), Latest: g.Max(DateOf))).ToList();
            var whole = lines.CountBy(l => l.Season).Where(c => c.Value == 1 && c.Key > 0).Select(c => c.Key).ToHashSet();
            // A season that came in parts stays apart, and the specials do too.
            return lines.GroupBy(l => whole.Contains(l.Season) ? (l.From, l.Latest?.Date, Apart: -1) : (l.From, l.Latest?.Date, Apart: l.Season)).Select(g => g.Key.From with
            {
                What = g.Count() > 1 && g.Key.Apart < 0 ? FormattingHelper.Numbered("Season", g.Select(l => l.Season))
                    : (several ? $"{(g.First().Season == 0 ? "Specials" : $"Season {g.First().Season}")} · " : "") + FormattingHelper.Episodes(g.SelectMany(l => l.Episodes).Select(e => e.EpisodeNumber)),
                Latest = g.Max(l => l.Latest),
                Releases = ReleasesOf(g.OrderBy(l => l.Season).SelectMany(l => l.Episodes).Select(e => known.TryGetValue(e.Id, out var i) ? i.Grab : null))
            });

            DateTime? DateOf(SonarrEpisodeRecord episode) => known.TryGetValue(episode.Id, out var i) ? i.Import.Date : added[episode.Id];
        }

        FileOrigin Of<T>((T Import, DownloadReason Reason, IArrHistory? Grab) i) where T : IArrHistory
        {
            var where = i.Grab != null ? i.Grab.Indexer?.Replace(" (Prowlarr)", "")
                : hashes[i.Import.DownloadId ?? ""].Concat(torrents[TitlePath.NameOf(i.Import.SourcePath)]).FirstOrDefault() is { } torrent && qbits.TryGetValue(torrent.QbittorrentInstanceId, out var name) ? $"qBittorrent {name}" : null;
            return new("", i.Reason, ChoiceOf(i.Grab), string.IsNullOrEmpty(where) ? null : where, null);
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

    // The source of a grab is the name of its release.
    private static IReadOnlyList<string> ReleasesOf(IEnumerable<IArrHistory?> grabs) => [.. grabs.Select(g => g?.SourcePath).OfType<string>().Where(n => n != "").Distinct()];

    private static DownloadChoice ChoiceOf(IArrHistory? grab) => grab?.ReleaseSource switch
    {
        "Rss" or "ReleasePush" or "Search" => DownloadChoice.Automatic,
        "UserInvokedSearch" => DownloadChoice.Searched,
        "InteractiveSearch" => DownloadChoice.PickedByHand,
        _ => DownloadChoice.Unknown
    };
}
