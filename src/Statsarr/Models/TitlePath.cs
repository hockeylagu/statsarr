using Statsarr.Services;

namespace Statsarr.Models;

/// <summary>A name of the file of a title on the disk, or the folder when it has several files. A download and its hardlink in the library are two.</summary>
/// <param name="Path">What the app calls it, when it is not known what that is on the disk.</param>
/// <param name="Apps">The apps that use it, with what they call it.</param>
public sealed record TitlePath(string Path, List<(string App, string Path)> Apps)
{
    private const int MaxTorrents = 3;

    /// <summary>The name of the file, also of a path from another system.</summary>
    public static string NameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    public static List<TitlePath> Of(MatchedMediaEntry entry, AppFolders folders)
    {
        var files = entry.GroupedEntries.Count > 0 ? entry.GroupedEntries : [entry];
        var library = files.SelectMany(e => new AppPath?[]
        {
            (e.PlexFile?.FilePath ?? e.PlexEpisodeFile?.FilePath) is { Length: > 0 } plex ? AppPath.Plex(plex) : null,
            e.RadarrMovie is { FilePath.Length: > 0 } movie ? AppPath.Radarr(movie.RadarrInstanceId, movie.FilePath) : null,
            e.SonarrEpisode is { FilePath.Length: > 0 } episode && (episode.Series ?? e.SonarrSeries ?? entry.SonarrSeries) is { } series ? AppPath.Sonarr(series.SonarrInstanceId, episode.FilePath) : null
        }).OfType<AppPath>().GroupBy(p => (p.App, p.Instance)).Select(Together);

        var torrents = entry.AllTorrents.DistinctBy(t => (t.QbittorrentInstanceId, t.Hash)).Select(t => files.Where(e => e.TorrentFile != null && e.Torrent?.Hash == t.Hash && e.Torrent.QbittorrentInstanceId == t.QbittorrentInstanceId)
                .Select(e => AppPath.Torrent(t, e.TorrentFile!.Name)).DefaultIfEmpty(new AppPath("qBittorrent", t.QbittorrentInstanceId, t.ContentPath)))
            .Select(Together).Where(p => p.Path != "").GroupBy(p => p.Instance)
            // A season can have one for each episode.
            .SelectMany(g => g.Select(p => p.Path).Distinct().Count() > MaxTorrents ? [Together(g)] : g.AsEnumerable());

        return [.. library.Concat(torrents).GroupBy(folders.Name, StringComparer.OrdinalIgnoreCase).Select(g => new TitlePath(g.Key, [.. g.Select(p => (p.App, p.Path)).Distinct()]))];
    }

    private static AppPath Together(IEnumerable<AppPath> files)
    {
        var all = files.DistinctBy(f => f.Path).ToList();
        return all.Count == 1 ? all[0] : all[0] with { Path = Folder(all.Select(f => f.Path).ToList()) };
    }

    /// <summary>The deepest folder that holds all of them.</summary>
    private static string Folder(List<string> paths)
    {
        var length = paths.Min(p => p.Length);
        var same = Enumerable.Range(0, length).TakeWhile(i => paths.All(p => p[i] == paths[0][i])).Count();
        var end = paths[0].LastIndexOfAny(['/', '\\'], Math.Max(0, same - 1));
        return end > 0 ? paths[0][..end] : paths[0];
    }
}
