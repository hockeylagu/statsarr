using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class MovieMatchingService : IMovieMatchingService
{
    private readonly IPlexService _plexService;
    private readonly IQbittorrentService _qbitService;
    private readonly IRadarrService _radarrService;
    private readonly ILogger<MovieMatchingService> _logger;

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".ts", ".m2ts", ".wmv", ".mov", ".flv", ".webm"
    };

    public MovieMatchingService(
        IPlexService plexService,
        IQbittorrentService qbitService,
        IRadarrService radarrService,
        ILogger<MovieMatchingService> logger)
    {
        _plexService = plexService;
        _qbitService = qbitService;
        _radarrService = radarrService;
        _logger = logger;
    }

    public async Task<List<MatchedMovieEntry>> GetMatchedMoviesAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Starting movie matching across services...");

        // 1. Get Radarr lookup data (includes bridge map)
        var radarrLookup = await _radarrService.GetMovieFileLookupAsync(ct);
        var radarrByFile = radarrLookup.MovieByImportedFile;
        var bridgeMap = radarrLookup.SourceToImportedMap;

        // 2. Map Plex movies
        var plexMovies = await _plexService.GetMovieRecordsAsync(ct);
        var plexByFile = MapPlexMovies(plexMovies, bridgeMap);

        // 3. Map qBit torrents
        var torrents = await _qbitService.GetTorrentsAsync(ct);
        var torrentFiles = await _qbitService.GetTorrentFileRecordsAsync(ct);
        var qbitByFile = MapQbitTorrents(torrents, torrentFiles, bridgeMap);

        // 4. Full outer join by filename
        var allFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in plexByFile.Keys) allFileNames.Add(k);
        foreach (var k in radarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in qbitByFile.Keys) allFileNames.Add(k);

        var results = new List<MatchedMovieEntry>(allFileNames.Count);
        var matchedRadarrMovieIds = new HashSet<int>();

        foreach (var fileName in allFileNames)
        {
            var entry = new MatchedMovieEntry { FileName = fileName };

            bool inPlex = plexByFile.TryGetValue(fileName, out var plexData);
            bool inRadarr = radarrByFile.TryGetValue(fileName, out var radarrData);
            bool inQbit = qbitByFile.TryGetValue(fileName, out var qbitData);

            if (inPlex)
            {
                entry.PlexMovie = plexData.Movie;
                entry.PlexFile = plexData.File;
            }
            if (inRadarr)
            {
                entry.RadarrMovie = radarrData.Movie;
                entry.RadarrHistory = radarrData.History;
                if (radarrData.Movie != null)
                {
                    matchedRadarrMovieIds.Add(radarrData.Movie.Id);
                }
            }
            if (inQbit)
            {
                entry.Torrent = qbitData.Torrent;
                entry.TorrentFile = qbitData.File;
            }

            entry.Status = (inPlex, inRadarr, inQbit) switch
            {
                (true, true, true) => MatchStatus.AllThree,
                (true, true, false) => MatchStatus.PlexAndRadarr,
                (true, false, true) => MatchStatus.PlexAndQbit,
                (false, true, true) => MatchStatus.RadarrAndQbit,
                (true, false, false) => MatchStatus.PlexOnly,
                (false, true, false) => MatchStatus.RadarrOnly,
                (false, false, true) => MatchStatus.QbitOnly,
                _ => MatchStatus.QbitOnly // shouldn't happen
            };

            results.Add(entry);
        }

        // 5. Add unmatched Radarr movies (Wanted/Missing/Scanning)
        foreach (var movie in radarrLookup.AllMovies)
        {
            if (!matchedRadarrMovieIds.Contains(movie.Id))
            {
                results.Add(new MatchedMovieEntry
                {
                    FileName = Path.GetFileName(movie.Path) ?? movie.Title,
                    RadarrMovie = movie,
                    Status = MatchStatus.RadarrOnly
                });
            }
        }

        _logger.LogInformation("Movie matching complete. {Total} unique files: AllThree={All3}, PlexOnly={PO}, RadarrOnly={RO}, QbitOnly={QO}",
            results.Count,
            results.Count(r => r.Status == MatchStatus.AllThree),
            results.Count(r => r.Status == MatchStatus.PlexOnly),
            results.Count(r => r.Status == MatchStatus.RadarrOnly),
            results.Count(r => r.Status == MatchStatus.QbitOnly));

        return results.OrderBy(r => r.FileName).ToList();
    }

    private Dictionary<string, (PlexMovieRecord Movie, PlexMovieFileRecord File)> MapPlexMovies(
        IEnumerable<PlexMovieRecord> plexMovies, 
        IReadOnlyDictionary<string, string> bridgeMap)
    {
        var plexByFile = new Dictionary<string, (PlexMovieRecord Movie, PlexMovieFileRecord File)>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in plexMovies)
        {
            foreach (var file in movie.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
                {
                    // Bridge: if this Plex filename is still the "source" name, index it by the "imported" name
                    var matchKey = bridgeMap.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                    plexByFile.TryAdd(matchKey, (movie, file));
                }
            }
        }
        return plexByFile;
    }

    private Dictionary<string, (TorrentRecord? Torrent, TorrentFileRecord File)> MapQbitTorrents(
        IEnumerable<TorrentRecord> torrents, 
        IEnumerable<TorrentFileRecord> torrentFiles, 
        IReadOnlyDictionary<string, string> bridgeMap)
    {
        var torrentLookup = torrents.ToDictionary(t => t.Hash, StringComparer.OrdinalIgnoreCase);
        var qbitByFile = new Dictionary<string, (TorrentRecord? Torrent, TorrentFileRecord File)>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in torrentFiles)
        {
            var fileName = Path.GetFileName(f.Name);
            if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
            {
                // Bridge: if this qBit filename is a known "source" for an "imported" file in Radarr, map it to the imported name
                var matchKey = bridgeMap.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                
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
