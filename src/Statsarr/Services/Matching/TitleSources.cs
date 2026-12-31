using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>What the apps say about their titles, as it was synced last.</summary>
public sealed record TitleSources(RadarrLookupResult Radarr, SonarrLookupResult Sonarr, List<PlexMovieRecord> PlexMovies, List<PlexEpisodeRecord> PlexEpisodes, List<PlexShowRecord> PlexShows,
    List<TorrentRecord> Torrents, List<TorrentFileRecord> TorrentFiles, List<TautulliHistoryRecord> Plays, List<SeerRequestRecord> Requests, List<ManualMatch> ManualMatches);

/// <summary>What Radarr and Sonarr have that belongs to a file. The rest is listed without one.</summary>
public sealed class LinkedIds
{
    public HashSet<int> Movies { get; } = [];
    public HashSet<int> Episodes { get; } = [];
    public HashSet<int> Series { get; } = [];
}
