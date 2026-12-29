namespace Statsarr.Models;

/// <summary>Where a title is on the disk. The path is a folder when it has several files.</summary>
public sealed record MediaFiles(int Count, string Path, string? Quality)
{
    public static MediaFiles? Of(MatchedMediaEntry entry)
    {
        var files = (entry.GroupedEntries.Count > 0 ? entry.GroupedEntries : [entry]).Select(e => (Entry: e, Path: PathOf(e))).Where(f => f.Path != null).ToList();
        if (files.Count == 0) return null;
        var largest = files.MaxBy(f => f.Entry.TotalSize);
        var quality = MediaQuality.Of(largest.Entry);
        return new(files.Count, files.Count == 1 ? largest.Path! : Folder(files.Select(f => f.Path!).ToList()), quality == largest.Entry.FileName ? null : quality);
    }

    private static string? PathOf(MatchedMediaEntry e) => new[]
    {
        e.PlexFile?.FilePath, e.PlexEpisodeFile?.FilePath, e.RadarrMovie?.FilePath, e.SonarrEpisode?.FilePath,
        e.TorrentFile != null && e.Torrent != null ? $"{e.Torrent.SavePath.TrimEnd('/', '\\')}/{e.TorrentFile.Name}" : null, e.Torrent?.ContentPath
    }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

    /// <summary>The deepest folder that holds all of them.</summary>
    private static string Folder(List<string> paths)
    {
        var length = paths.Min(p => p.Length);
        var same = Enumerable.Range(0, length).TakeWhile(i => paths.All(p => p[i] == paths[0][i])).Count();
        var end = paths[0].LastIndexOfAny(['/', '\\'], Math.Max(0, same - 1));
        return end > 0 ? paths[0][..end] : paths[0];
    }
}
