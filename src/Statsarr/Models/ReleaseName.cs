using System.Text.RegularExpressions;

namespace Statsarr.Models;

/// <summary>Reads a title from the name of a download, for files that Radarr, Sonarr and Plex do not know.</summary>
public static partial class ReleaseName
{
    /// <summary>"Uncharted (2022) · 4K" or "True Detective - Season 01 · 1080p", or the name itself when it holds no year, season or episode.</summary>
    public static string TitleOf(string name)
    {
        string title;
        if (Episode().Match(name) is { Success: true } episode && Clean(name[..episode.Index]) is { Length: > 0 } show)
            title = $"{show} - {(episode.Groups["e"].Success ? $"S{int.Parse(episode.Groups["s"].Value):D2}{episode.Groups["e"].Value.ToUpperInvariant()}"
                : episode.Groups["to"].Success ? $"Seasons {episode.Groups["s"].Value}-{episode.Groups["to"].Value}"
                : $"Season {int.Parse(episode.Groups["s"].Value):D2}")}";
        // A title can hold a year itself, such as "Wonder Woman 1984 (2020)", so the last one counts.
        else if (Year().Matches(name).LastOrDefault(m => Clean(name[..m.Index]).Length > 0) is { } year)
            title = $"{Clean(name[..year.Index])} ({year.Value})";
        else return name;

        var quality = MediaQuality.OfFile(name);
        return quality == name ? title : $"{title} · {quality}";
    }

    private static string Clean(string text) => Spaces().Replace(Brackets().Replace(text, " "), " ").Trim(' ', '-', '(', '[');

    [GeneratedRegex(@"(?<![a-z0-9])S(?<s>\d{1,2})(?<e>(?:-?E\d{1,3})+)(?!\d)|(?:(?<![a-z0-9])S|(?:Season|Saison)[\s._-]*)(?<s>\d{1,2})(?:-S?(?<to>\d{1,2}))?(?![\da-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Episode();
    [GeneratedRegex(@"(?<![\da-z])(?:19|20)\d\d(?![\da-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Year();
    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")]
    private static partial Regex Brackets();
    [GeneratedRegex(@"[\s._]+")]
    private static partial Regex Spaces();
}
