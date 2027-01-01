namespace Statsarr.Models;

/// <summary>The files of a title. <see cref="TitlePath"/> says where they are.</summary>
public sealed record MediaFiles(int Count, string? Quality)
{
    public static MediaFiles? Of(MatchedMediaEntry entry)
    {
        var files = In(entry);
        if (files.Count == 0) return null;
        var largest = files.MaxBy(f => f.TotalSize)!;
        var quality = MediaQuality.Of(largest);
        return new(files.Count, quality == largest.FileName ? null : quality);
    }

    /// <summary>The parts that have a file. An episode can be listed only because it is monitored.</summary>
    public static List<MatchedMediaEntry> In(MatchedMediaEntry entry) => (entry.GroupedEntries.Count > 0 ? entry.GroupedEntries : [entry]).Where(HasPath).ToList();

    private static bool HasPath(MatchedMediaEntry e) => new[]
    {
        e.PlexFile?.FilePath, e.PlexEpisodeFile?.FilePath, e.RadarrMovie?.FilePath, e.SonarrEpisode?.FilePath, e.TorrentFile?.Name, e.Torrent?.ContentPath
    }.Any(p => !string.IsNullOrWhiteSpace(p));
}
