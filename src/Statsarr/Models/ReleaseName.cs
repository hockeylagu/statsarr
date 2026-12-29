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
            title = $"{show} - {Part(episode)}";
        // A title can hold a year itself, such as "Wonder Woman 1984 (2020)", so the last one counts.
        else if (Year().Matches(name).LastOrDefault(m => Clean(name[..m.Index]).Length > 0) is { } year)
            title = $"{Clean(name[..year.Index])} ({year.Value})";
        else return name;

        var quality = MediaQuality.OfFile(name);
        return quality == name ? title : $"{title} · {quality}";
    }

    /// <summary>"S02E04", "Season 02" or "Seasons 1-3", or null when the name says none.</summary>
    public static string? PartOf(string name) => Episode().Match(name) is { Success: true } episode ? Part(episode) : null;

    private static string Part(Match episode) =>
        episode.Groups["e"].Success ? $"S{int.Parse(episode.Groups["s"].Value):D2}{episode.Groups["e"].Value.ToUpperInvariant()}"
        : episode.Groups["to"].Success ? $"Seasons {episode.Groups["s"].Value}-{episode.Groups["to"].Value}"
        : $"Season {int.Parse(episode.Groups["s"].Value):D2}";

    /// <summary>Who released it: "GROUP" in "Heat.1995.2160p.x265-GROUP.mkv".</summary>
    public static string? GroupOf(string name) => Group().Match(name) is { Success: true } group ? group.Groups[1].Value : null;

    /// <summary>What the name of a file says about it. The title is null when nothing shows where it ends.</summary>
    public static (string? Title, int? Year, int? Season, int? Episode) Read(string name)
    {
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        if (Episode().Match(name) is { Success: true } episode)
        {
            var show = Clean(name[..episode.Index]);
            int? number = episode.Groups["e"].Success ? int.Parse(FirstNumber().Match(episode.Groups["e"].Value).Value) : null;
            return (show.Length > 0 ? show : null, null, int.Parse(episode.Groups["s"].Value), number);
        }
        return Year().Matches(name).LastOrDefault(m => Clean(name[..m.Index]).Length > 0) is { } year
            ? (Clean(name[..year.Index]), int.Parse(year.Value), null, null) : default;
    }

    private static string Clean(string text) => Spaces().Replace(Brackets().Replace(text, " "), " ").Trim(' ', '-', '(', '[');

    [GeneratedRegex(@"(?<![a-z0-9])S(?<s>\d{1,2})(?<e>(?:-?E\d{1,3})+)(?!\d)|(?:(?<![a-z0-9])S|(?:Season|Saison)[\s._-]*)(?<s>\d{1,2})(?:-S?(?<to>\d{1,2}))?(?![\da-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Episode();
    [GeneratedRegex(@"(?<![\da-z])(?:19|20)\d\d(?![\da-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Year();
    [GeneratedRegex(@"-([A-Za-z0-9]*[A-Za-z][A-Za-z0-9]*)(?:\.(?:mkv|mp4|avi|m4v|ts))?$")]
    private static partial Regex Group();
    [GeneratedRegex(@"\d+")]
    private static partial Regex FirstNumber();
    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")]
    private static partial Regex Brackets();
    [GeneratedRegex(@"[\s._]+")]
    private static partial Regex Spaces();
}
