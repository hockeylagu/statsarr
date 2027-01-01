using System.Text.RegularExpressions;

namespace Statsarr.Models;

/// <summary>Names the version of a file, such as "4K REMUX", from its name or else from what Plex reports.</summary>
public static partial class MediaQuality
{
    public static string Of(TitleInfo entry)
    {
        var kind = string.Concat(Kind().Matches(entry.FileName).Select(m => m.Value.ToUpperInvariant()).Distinct().Select(k => " " + k));
        return Resolution(entry) is { } resolution ? resolution + kind : kind.Length > 0 ? kind[1..] : entry.FileName;
    }

    /// <summary>Null when the name of the file doesn't say.</summary>
    public static string? InFile(string path)
    {
        var name = TitlePath.NameOf(path);
        return OfFile(name) is var quality && quality != name ? quality : null;
    }

    public static string OfFile(string fileName) => Of(new MatchedMediaEntry { FileName = fileName });

    /// <summary>"1080p + 4K" when most episodes of a season are there in both, "1080p × 2" for two files of the same, otherwise null.</summary>
    public static string? VersionsOf(MatchedMediaEntry season)
    {
        var episodes = season.GroupedEntries.Where(e => e.TotalSize > 0)
            .GroupBy(e => e.PlexEpisode?.PlexKey ?? (e.SonarrEpisode is { } episode ? $"sonarr:{episode.Id}" : e.FileName)).ToList();
        var repeated = episodes.Where(g => g.Count() > 1).ToList();
        if (repeated.Count == 0 || repeated.Count * 2 < episodes.Count) return null;
        var qualities = repeated.SelectMany(g => g).Select(Resolution).OfType<string>().Distinct().OrderBy(q => q == "4K").ThenBy(q => q.Length).ThenBy(q => q).ToList();
        return qualities.Count > 1 ? string.Join(" + ", qualities) : $"{qualities.FirstOrDefault()} × {repeated.Max(g => g.Count())}".Trim();
    }

    private static string? Resolution(TitleInfo entry)
    {
        var text = InName().Match(entry.FileName) is { Success: true } name ? name.Value : entry.PlexFile?.Resolution ?? entry.PlexEpisodeFile?.Resolution;
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.ToLowerInvariant();
        return text is "2160p" or "2160" or "4k" ? "4K" : text.All(char.IsDigit) ? text + "p" : text;
    }

    [GeneratedRegex(@"\b(2160p|1080p|720p|576p|480p)\b", RegexOptions.IgnoreCase)]
    private static partial Regex InName();

    [GeneratedRegex(@"\b(REMUX|REPACK)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Kind();
}
