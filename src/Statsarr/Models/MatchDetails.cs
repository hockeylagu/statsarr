using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>What linked the apps of a title and what it is called elsewhere, in words.</summary>
/// <param name="Links">Two apps and what they have in common, such as "Plex and Radarr" and "Same file name".</param>
/// <param name="Ids">Its numbers at TMDB, TVDB and IMDb. One that two apps don't agree on has both.</param>
/// <param name="Conflict">The kind of number that Plex has another one of than Radarr or Sonarr, so one of them can be wrong.</param>
public sealed record MatchDetails(List<(string Apps, string By)> Links, List<(string Name, string Id)> Ids, string? Conflict)
{
    /// <param name="show">The show in Plex, which is not part of the entry.</param>
    public static MatchDetails Of(MatchedMediaEntry entry, PlexShowRecord? show)
    {
        var links = entry.MatchReasons.Select(r => (Apps: NameOf(r.Link), By: TextOf(r))).Where(l => l.By != null)
            .GroupBy(l => l.Apps).Select(g => (g.Key, Sentence(g.Select(l => l.By!).Distinct()))).ToList();
        // One fixed file is enough to call a season matched by hand.
        var byHand = entry.GroupedEntries.Count(e => e.IsManualMatch);
        if (byHand > 0 && byHand < entry.GroupedEntries.Count) links.Add(("Fixed by hand", $"{byHand} of {entry.GroupedEntries.Count} files"));

        var series = entry.AllSeries.FirstOrDefault();
        var (movie, request) = (entry.PlexMovie, entry.SeerRequest);
        var tmdb = IdOf(movie?.TmdbId ?? show?.TmdbId, "Radarr", entry.RadarrMovie?.TmdbId);
        var tvdb = IdOf(entry.PlexShowTvdbId ?? show?.TvdbId, "Sonarr", series?.TvdbId);
        List<(string, string?)> ids =
        [
            ("TMDB", tmdb.Text ?? Positive(request?.TmdbId)?.ToString()),
            ("TVDB", tvdb.Text ?? Positive(request?.TvdbId)?.ToString()),
            ("IMDb", movie?.ImdbId ?? show?.ImdbId)
        ];
        return new(links, [.. ids.Where(i => !string.IsNullOrEmpty(i.Item2)).Select(i => (i.Item1, i.Item2!))], tmdb.Differs ? "TMDB" : tvdb.Differs ? "TVDB" : null);
    }

    private static (string? Text, bool Differs) IdOf(int? inPlex, string app, int? inApp) => (Positive(inPlex), Positive(inApp)) switch
    {
        ({ } plex, { } other) when plex != other => ($"{plex} in Plex, {other} in {app}", true),
        var (plex, other) => ((plex ?? other)?.ToString(), false)
    };

    // The apps use 0 for none.
    private static int? Positive(int? id) => id > 0 ? id : null;

    private static string Sentence(IEnumerable<string> parts) => string.Join(", ", parts.Select((p, i) => i == 0 ? p : char.ToLowerInvariant(p[0]) + p[1..]));

    private static string NameOf(string link) => link.Replace("qBit", "qBittorrent").Replace("↔", " and ");

    // The torrents and the episodes of a file have a box of their own, and a match by hand is in the heading.
    private static string? TextOf(MatchReason reason)
    {
        var app = reason.Link.Contains("Radarr") ? "Radarr" : "Sonarr";
        return reason.Method switch
        {
            MatchMethod.ExactFilename => "Same file name",
            MatchMethod.HistoryBridge => $"Import history of {app}",
            MatchMethod.DownloadHash => $"Download ID in {app}",
            MatchMethod.ExternalId => $"Same {(app == "Radarr" ? "TMDB" : "TVDB")} ID",
            MatchMethod.FolderPath => "Same folder name",
            MatchMethod.ExactSize => "Same file size",
            MatchMethod.SharedFile => "Same file on disk",
            _ => null
        };
    }
}
