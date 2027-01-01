using System.Text.RegularExpressions;

namespace Statsarr.Helpers;

/// <summary>What the name and the folders of a media file say. The apps can run on another system, so both kinds of slashes count.</summary>
public static class MediaPath
{
    internal static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".wmv", ".mov", ".flv", ".webm", ".m4v", ".mpg", ".mpeg"
    };

    /// <summary>The folders and the name.</summary>
    internal static string[] Parts(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

    // Matches S01E01, S01E01E02, S01E01-E02, S01E01_E02, S01E01-02, S01E01E02E03
    private static readonly Regex SeasonEpisodeRegex = new(
        @"S(?<season>\d{1,3})E(?<ep1>\d{1,3})(?<rest>(?:(?:[-_]?E|[-_])\d{1,3})*)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ExtraEpisodeTokenRegex = new(
        @"(?<sep>[-_]?E|[-_])(?<ep>\d{1,3})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TmdbTagRegex = new(
        @"\{tmdb-(?<id>\d+)\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TvdbTagRegex = new(
        @"\{tvdb-(?<id>\d+)\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    internal static (int Season, List<int> Episodes)? Episodes(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;

        var m = SeasonEpisodeRegex.Match(fileName);
        if (!m.Success) return null;

        if (!int.TryParse(m.Groups["season"].Value, out int season) ||
            !int.TryParse(m.Groups["ep1"].Value, out int ep1))
        {
            return null;
        }

        var episodes = new List<int> { ep1 };
        var rest = m.Groups["rest"].Value;
        if (!string.IsNullOrEmpty(rest))
        {
            int prev = ep1;
            foreach (Match token in ExtraEpisodeTokenRegex.Matches(rest))
            {
                if (!int.TryParse(token.Groups["ep"].Value, out int nextEp)) continue;
                var sep = token.Groups["sep"].Value;
                bool isRange = sep.StartsWith('-') && nextEp > prev && (nextEp - prev) <= 6;
                if (isRange)
                {
                    for (int e = prev + 1; e <= nextEp; e++)
                    {
                        if (!episodes.Contains(e)) episodes.Add(e);
                    }
                }
                else if (!episodes.Contains(nextEp))
                {
                    episodes.Add(nextEp);
                }
                prev = nextEp;
            }
        }

        return (season, episodes);
    }

    /// <summary>From a tag in the path, such as {tmdb-123}.</summary>
    public static int? TmdbId(string? path) => Tag(path, TmdbTagRegex);
    public static int? TvdbId(string? path) => Tag(path, TvdbTagRegex);

    private static int? Tag(string? path, Regex regex)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var m = regex.Match(path);
        return m.Success && int.TryParse(m.Groups["id"].Value, out int id) ? id : null;
    }

    public static string Leaf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var parts = Folders(path);
        return parts.Length > 0 ? parts[^1] : string.Empty;
    }

    public static string Parent(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
        var parts = Folders(filePath);
        return parts.Length >= 2 ? parts[^2] : string.Empty;
    }

    public static string[] Folders(string path)
    {
        return path.Replace('\\', '/').TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    public static bool IsNamed(string? path, string fileName) =>
        fileName.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);

    public static bool IsVideo(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && VideoExtensions.Contains(ext);
    }
}
