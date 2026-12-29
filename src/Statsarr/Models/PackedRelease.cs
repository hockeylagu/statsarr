using System.Text.RegularExpressions;

namespace Statsarr.Models;

/// <summary>A movie or episode in a torrent without an ordinary video file: a Blu-ray or DVD folder, a disc image or RAR parts.</summary>
public static partial class PackedRelease
{
    // Menus and playlists of a disc say nothing.
    private const long MinPart = 10L * 1024 * 1024;

    /// <param name="name">Games and software use RAR and ISO too, so for those the name has to be the name of a video.</param>
    /// <param name="files">The files of the torrent, and which ones are ordinary videos. A small one is only a sample.</param>
    public static bool Is(string name, IReadOnlyCollection<(string Name, long Size, bool IsVideo)> files)
    {
        var parts = files.Where(f => IsPart(f.Name, f.Size)).ToList();
        return parts.Sum(p => p.Size) > files.Where(f => f.IsVideo).Sum(f => f.Size)
            && (parts.Any(p => Disc().IsMatch(p.Name)) || VideoName().IsMatch(name));
    }

    public static bool IsPart(string file, long size) => size >= MinPart && (Disc().IsMatch(file) || Archive().IsMatch(file));

    public static bool IsPart(MatchedMediaEntry entry) => IsPart(entry.FileName, entry.TotalSize);

    [GeneratedRegex(@"\.(m2ts|vob)$", RegexOptions.IgnoreCase)]
    private static partial Regex Disc();

    [GeneratedRegex(@"\.(rar|r\d\d|iso)$", RegexOptions.IgnoreCase)]
    private static partial Regex Archive();

    [GeneratedRegex(@"\b(480p|576p|720p|1080[pi]|2160p|[xh]\.?26[45]|hevc|xvid|divx|blu-?ray|bdrip|dvdrip|web-?dl|web-?rip|hdtv)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VideoName();
}
