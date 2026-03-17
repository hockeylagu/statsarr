using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class MediaMatchingService : IMediaMatchingService
{
    private readonly IPlexService _plexService;
    private readonly IQbittorrentService _qbitService;
    private readonly IRadarrService _radarrService;
    private readonly ISonarrService _sonarrService;
    private readonly ILogger<MediaMatchingService> _logger;

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".ts", ".m2ts", ".wmv", ".mov", ".flv", ".webm"
    };

    public MediaMatchingService(
        IPlexService plexService,
        IQbittorrentService qbitService,
        IRadarrService radarrService,
        ISonarrService sonarrService,
        ILogger<MediaMatchingService> logger)
    {
        _plexService = plexService;
        _qbitService = qbitService;
        _radarrService = radarrService;
        _sonarrService = sonarrService;
        _logger = logger;
    }

    public async Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Starting media matching across services...");

        // 1. Get lookup data
        var radarrLookup = await _radarrService.GetMovieFileLookupAsync(ct);
        var sonarrLookup = await _sonarrService.GetEpisodeFileLookupAsync(ct);
        
        var radarrByFile = radarrLookup.MovieByImportedFile;
        var sonarrByFile = sonarrLookup.EpisodeByImportedFile;
        
        var radarrBridge = radarrLookup.SourceToImportedMap;
        var sonarrBridge = sonarrLookup.SourceToImportedMap;

        // 2. Map Plex (Movies and Episodes)
        var plexMovies = await _plexService.GetMovieRecordsAsync(ct);
        var plexEpisodes = await _plexService.GetEpisodeRecordsAsync(ct: ct);
        
        var plexByFile = MapPlexMedia(plexMovies, plexEpisodes, radarrBridge, sonarrBridge);

        // 3. Map qBit torrents
        var torrents = await _qbitService.GetTorrentsAsync(ct);
        var torrentFiles = await _qbitService.GetTorrentFileRecordsAsync(ct);
        var qbitByFile = MapQbitTorrents(torrents, torrentFiles, radarrBridge, sonarrBridge);

        // 4. Full outer join by filename
        var allFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in plexByFile.Keys) allFileNames.Add(k);
        foreach (var k in radarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in sonarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in qbitByFile.Keys) allFileNames.Add(k);

        var results = new List<MatchedMediaEntry>(allFileNames.Count);
        var matchedRadarrMovieIds = new HashSet<int>();
        var matchedSonarrEpisodeIds = new HashSet<int>();
        var matchedSonarrSeriesIds = new HashSet<int>();

        foreach (var fileName in allFileNames)
        {
            var entry = new MatchedMediaEntry { FileName = fileName };

            bool inPlex = plexByFile.TryGetValue(fileName, out var plexData);
            bool inRadarr = radarrByFile.TryGetValue(fileName, out var radarrData);
            bool inSonarr = sonarrByFile.TryGetValue(fileName, out var sonarrData);
            bool inQbit = qbitByFile.TryGetValue(fileName, out var qbitData);

            // Track matched IDs before potential conflict resolution
            if (inRadarr && radarrData.Movie != null) matchedRadarrMovieIds.Add(radarrData.Movie.Id);
            if (inSonarr)
            {
                if (sonarrData.Episode != null) matchedSonarrEpisodeIds.Add(sonarrData.Episode.Id);
                if (sonarrData.Series != null) matchedSonarrSeriesIds.Add(sonarrData.Series.Id);
            }

            // Constraint: a torrent can't match both a movie or a show
            if (inRadarr && inSonarr)
            {
                _logger.LogWarning("File {FileName} matched in both Radarr and Sonarr history. Prioritizing Radarr.", fileName);
                inSonarr = false;
            }

            if (inPlex)
            {
                entry.PlexMovie = plexData.Movie;
                entry.PlexFile = plexData.MovieFile;
                entry.PlexEpisode = plexData.Episode;
                entry.PlexEpisodeFile = plexData.EpisodeFile;
            }
            if (inRadarr)
            {
                entry.RadarrMovie = radarrData.Movie;
                entry.RadarrHistory = radarrData.History;
            }
            if (inSonarr)
            {
                entry.SonarrSeries = sonarrData.Series;
                entry.SonarrEpisode = sonarrData.Episode;
                entry.SonarrHistory = sonarrData.History;
            }
            if (inQbit)
            {
                entry.Torrent = qbitData.Torrent;
                entry.TorrentFile = qbitData.File;
            }

            entry.Status = (inPlex, inRadarr, inSonarr, inQbit) switch
            {
                (true, true, false, true) => MatchStatus.AllThreeRadarr,
                (true, false, true, true) => MatchStatus.AllThreeSonarr,
                (true, true, false, false) => MatchStatus.PlexAndRadarr,
                (true, false, true, false) => MatchStatus.PlexAndSonarr,
                (true, false, false, true) => MatchStatus.PlexAndQbit,
                (false, true, false, true) => MatchStatus.RadarrAndQbit,
                (false, false, true, true) => MatchStatus.SonarrAndQbit,
                (true, false, false, false) => MatchStatus.PlexOnly,
                (false, true, false, false) => MatchStatus.RadarrOnly,
                (false, false, true, false) => MatchStatus.SonarrOnly,
                (false, false, false, true) => MatchStatus.QbitOnly,
                _ => MatchStatus.QbitOnly
            };

            results.Add(entry);
        }

        // 5. Add unmatched Radarr movies
        foreach (var movie in radarrLookup.AllMovies)
        {
            if (!matchedRadarrMovieIds.Contains(movie.Id))
            {
                results.Add(new MatchedMediaEntry
                {
                    FileName = Path.GetFileName(movie.Path) ?? movie.Title,
                    RadarrMovie = movie,
                    Status = MatchStatus.RadarrOnly
                });
            }
        }
        
        // 6. Add unmatched Sonarr series
        var allSeriesData = await _sonarrService.GetSeriesRecordsAsync(ct);
        foreach (var series in allSeriesData)
        {
            if (!matchedSonarrSeriesIds.Contains(series.Id))
            {
                results.Add(new MatchedMediaEntry
                {
                    FileName = series.Title, // Use title for series that don't have a path-based download yet
                    SonarrSeries = series,
                    Status = MatchStatus.SonarrOnly
                });
            }
        }

        _logger.LogInformation("Media matching complete. {Total} unique files.", results.Count);

        return results.OrderBy(r => r.FileName).ToList();
    }

    private Dictionary<string, (PlexMovieRecord? Movie, PlexMovieFileRecord? MovieFile, PlexEpisodeRecord? Episode, PlexEpisodeFileRecord? EpisodeFile)> MapPlexMedia(
        IEnumerable<PlexMovieRecord> movies,
        IEnumerable<PlexEpisodeRecord> episodes,
        IReadOnlyDictionary<string, string> radarrBridge,
        IReadOnlyDictionary<string, string> sonarrBridge)
    {
        var plexByFile = new Dictionary<string, (PlexMovieRecord? Movie, PlexMovieFileRecord? MovieFile, PlexEpisodeRecord? Episode, PlexEpisodeFileRecord? EpisodeFile)>(StringComparer.OrdinalIgnoreCase);
        
        foreach (var movie in movies)
        {
            foreach (var file in movie.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
                {
                    var matchKey = radarrBridge.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                    plexByFile.TryAdd(matchKey, (movie, file, null, null));
                }
            }
        }

        foreach (var episode in episodes)
        {
            foreach (var file in episode.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
                {
                    var matchKey = sonarrBridge.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                    plexByFile.TryAdd(matchKey, (null, null, episode, file));
                }
            }
        }

        return plexByFile;
    }

    private Dictionary<string, (TorrentRecord? Torrent, TorrentFileRecord File)> MapQbitTorrents(
        IEnumerable<TorrentRecord> torrents, 
        IEnumerable<TorrentFileRecord> torrentFiles, 
        IReadOnlyDictionary<string, string> radarrBridge,
        IReadOnlyDictionary<string, string> sonarrBridge)
    {
        var torrentLookup = torrents.ToDictionary(t => t.Hash, StringComparer.OrdinalIgnoreCase);
        var qbitByFile = new Dictionary<string, (TorrentRecord? Torrent, TorrentFileRecord File)>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in torrentFiles)
        {
            var fileName = Path.GetFileName(f.Name);
            if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
            {
                // Try Radarr bridge first, then Sonarr bridge
                var matchKey = radarrBridge.TryGetValue(fileName, out var radarrImported) 
                    ? radarrImported 
                    : (sonarrBridge.TryGetValue(fileName, out var sonarrImported) ? sonarrImported : fileName);
                
                torrentLookup.TryGetValue(f.TorrentHash, out var torrent);
                qbitByFile.TryAdd(matchKey, (torrent, f));
            }
        }
        return qbitByFile;
    }

    private static bool IsVideoFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && VideoExtensions.Contains(ext);
    }
}
