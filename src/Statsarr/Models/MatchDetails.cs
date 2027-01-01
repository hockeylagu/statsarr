using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>The number of a title on a site, with its page there.</summary>
/// <param name="Name">The site, and also the app that has this number when another app has a different one.</param>
public sealed record SiteId(string Name, string Id, string Url)
{
    // Movies and shows are numbered apart.
    public static SiteId Tmdb(string name, int id, bool isMovie) => new(name, $"{id}", $"https://www.themoviedb.org/{(isMovie ? "movie" : "tv")}/{id}");
    public static SiteId Tvdb(string name, int id, bool isMovie) => new(name, $"{id}", $"https://www.thetvdb.com/dereferrer/{(isMovie ? "movie" : "series")}/{id}");
}

/// <summary>What linked the apps of a title and what it is called elsewhere, in words.</summary>
/// <param name="Links">Two apps and what they have in common, such as "Plex and Radarr" and "Same file name".</param>
/// <param name="Ids">Its numbers at TMDB, TVDB and IMDb. One that two apps don't agree on is there twice.</param>
/// <param name="Conflict">The kind of number that Plex has another one of than Radarr or Sonarr, so one of them can be wrong.</param>
public sealed record MatchDetails(List<(string Apps, string By)> Links, List<SiteId> Ids, string? Conflict)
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
        var isMovie = movie != null || entry.RadarrMovie != null || request?.MediaType == "movie";
        var tmdb = IdsOf("TMDB", (name, id) => SiteId.Tmdb(name, id, isMovie), movie?.TmdbId ?? show?.TmdbId, "Radarr", entry.RadarrMovie?.TmdbId, request?.TmdbId);
        var tvdb = IdsOf("TVDB", (name, id) => SiteId.Tvdb(name, id, isMovie), entry.PlexShowTvdbId ?? show?.TvdbId, "Sonarr", series?.TvdbId, request?.TvdbId);
        List<SiteId> imdb = (movie?.ImdbId ?? show?.ImdbId) is { Length: > 0 } id ? [new("IMDb", id, $"https://www.imdb.com/title/{Uri.EscapeDataString(id)}/")] : [];
        return new(links, [.. tmdb, .. tvdb, .. imdb], tmdb.Count > 1 ? "TMDB" : tvdb.Count > 1 ? "TVDB" : null);
    }

    /// <summary>One, or two when Plex has another one than the app.</summary>
    private static List<SiteId> IdsOf(string site, Func<string, int, SiteId> idOf, int? inPlex, string app, int? inApp, int? inRequest) =>
        (Positive(inPlex), Positive(inApp)) switch
        {
            ({ } plex, { } other) when plex != other => [idOf($"{site} in Plex", plex), idOf($"{site} in {app}", other)],
            var (plex, other) => (plex ?? other ?? Positive(inRequest)) is { } id ? [idOf(site, id)] : []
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
