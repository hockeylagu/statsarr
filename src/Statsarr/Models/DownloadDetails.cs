using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>Whether Radarr or Sonarr has the files of a title and still looks for them, in words. What nothing says is null.</summary>
/// <param name="App">The Radarr or Sonarr it is in, by name, because a movie can be in several.</param>
/// <param name="Monitoring">For a season, only about that season.</param>
/// <param name="Show">Whether more of the show is coming, and whether Sonarr would download it.</param>
/// <param name="Movie">Why there can be no file yet.</param>
/// <param name="Wanted">Since when there should be a file. Only once the movie is released.</param>
/// <param name="Available">When Seer's request was there to watch.</param>
public sealed record DownloadDetails(bool HasFile, string? App, string? Monitoring, string? Show, string? Movie, DateTime? Wanted, DateTime? Available)
{
    /// <summary>Null for a download that no app or person asked for.</summary>
    public static DownloadDetails? Of(MatchedMediaEntry entry)
    {
        var available = entry.SeerRequest?.FulfilledAt;
        var hasFile = entry.HasFile || entry.IsDownloaded;
        if (entry.RadarrMovie is { } movie)
        {
            var missing = !hasFile && !(movie.FileId > 0);
            return new(!missing, NameOf("Radarr", movie.RadarrInstance?.Name), Text(movie.Monitored), null, MovieStatus(movie.Status),
                missing && movie is { Monitored: true, Status: "released" } ? movie.WantedSince : null, available);
        }
        if (entry.AllSeries.FirstOrDefault() is { } series)
            return new(hasFile, NameOf("Sonarr", series.SonarrInstance?.Name), MonitoringOf(series, entry), ShowStatus(series), null, null, available);
        return entry.SeerRequest == null ? null : new(hasFile, null, null, null, null, null, available);
    }

    // Episodes keep their own setting when the show is no longer monitored, but then Sonarr doesn't look for them.
    private static string MonitoringOf(SonarrSeriesRecord series, MatchedMediaEntry entry)
    {
        var episodes = entry.GroupedEntries.Append(entry).SelectMany(e => e.AdditionalSonarrEpisodes.Append(e.SonarrEpisode).Append(e.SonarrEpisode2))
            .OfType<SonarrEpisodeRecord>().DistinctBy(e => e.Id).ToList();
        var monitored = episodes.Count(e => e.Monitored);
        return series.Monitored && monitored > 0 && monitored < episodes.Count ? $"{monitored} of {episodes.Count} episodes monitored"
            : Text(series.Monitored && (monitored > 0 || episodes.Count == 0));
    }

    private static string Text(bool monitored) => monitored ? "Monitored" : "Not monitored";

    // Most people name them after the app, such as "radarr-4k".
    private static string NameOf(string app, string? name) => string.IsNullOrWhiteSpace(name) || name.Equals(app, StringComparison.OrdinalIgnoreCase) ? app
        : name.Contains(app, StringComparison.OrdinalIgnoreCase) ? name : $"{app} · {name}";

    private static string? ShowStatus(SonarrSeriesRecord series) => series.Status switch
    {
        "ended" => "Ended",
        "deleted" => "Removed from TVDB",
        "continuing" or "upcoming" => $"{(series.Status == "upcoming" ? "Upcoming" : "Continuing")} · next season {(series.WillDownloadMore ? "monitored" : "not monitored")}",
        _ => null
    };

    private static string? MovieStatus(string? status) => status switch
    {
        "tba" => "No release date yet",
        "announced" => "Announced",
        "inCinemas" => "In cinemas",
        "deleted" => "Removed from TMDB",
        _ => null
    };
}
