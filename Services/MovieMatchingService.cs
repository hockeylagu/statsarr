using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class MovieMatchingService : IMovieMatchingService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<MovieMatchingService> _logger;

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".ts", ".m2ts", ".wmv", ".mov", ".flv", ".webm"
    };

    private readonly IRadarrService _radarrService;

    public MovieMatchingService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IRadarrService radarrService,
        ILogger<MovieMatchingService> logger)
    {
        _dbContextFactory = dbContextFactory;
        _radarrService = radarrService;
        _logger = logger;
    }

    public async Task<List<MatchedMovieEntry>> GetMatchedMoviesAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();

        _logger.LogInformation("Starting movie matching across services...");

        // 1. Load Plex movies with their files
        var plexMovies = await db.PlexMovieRecords
            .Include(m => m.MediaFiles)
            .AsNoTracking()
            .ToListAsync(ct);

        // 2. Load Radarr movie lookup (using centralized service logic)
        var radarrLookup = await _radarrService.GetMovieFileLookupAsync(ct);
        var radarrByFile = radarrLookup.MovieByImportedFile;
        var sourceToImportedMap = radarrLookup.SourceToImportedMap;

        // 3. Load qBit torrent files (video files only)
        var torrentFiles = await db.TorrentFileRecords
            .AsNoTracking()
            .ToListAsync(ct);

        var torrents = await db.TorrentRecords
            .AsNoTracking()
            .ToListAsync(ct);

        // Build lookup dictionaries keyed by lowercase filename

        // Plex: filename -> (movie, file)
        var plexByFile = new Dictionary<string, (PlexMovieRecord Movie, PlexMovieFileRecord File)>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in plexMovies)
        {
            foreach (var file in movie.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
                {
                    // Bridge: if this Plex filename is still the "source" name, index it by the "imported" name
                    var matchKey = sourceToImportedMap.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                    plexByFile.TryAdd(matchKey, (movie, file));
                }
            }
        }

        // qBit: filename -> (torrent, file)
        var torrentLookup = torrents.ToDictionary(t => t.Hash, StringComparer.OrdinalIgnoreCase);

        var qbitByFile = new Dictionary<string, (TorrentRecord? Torrent, TorrentFileRecord File)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in torrentFiles)
        {
            var fileName = Path.GetFileName(f.Name);
            if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
            {
                // Bridge: if this qBit filename is a known "source" for an "imported" file in Radarr, map it to the imported name
                var matchKey = sourceToImportedMap.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                
                torrentLookup.TryGetValue(f.TorrentHash, out var torrent);
                qbitByFile.TryAdd(matchKey, (torrent, f));
            }
        }

        // Full outer join by filename
        var allFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in plexByFile.Keys) allFileNames.Add(k);
        foreach (var k in radarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in qbitByFile.Keys) allFileNames.Add(k);

        var results = new List<MatchedMovieEntry>(allFileNames.Count);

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

        _logger.LogInformation("Movie matching complete. {Total} unique files: AllThree={All3}, PlexOnly={PO}, RadarrOnly={RO}, QbitOnly={QO}",
            results.Count,
            results.Count(r => r.Status == MatchStatus.AllThree),
            results.Count(r => r.Status == MatchStatus.PlexOnly),
            results.Count(r => r.Status == MatchStatus.RadarrOnly),
            results.Count(r => r.Status == MatchStatus.QbitOnly));

        return results.OrderBy(r => r.FileName).ToList();
    }

    private static bool IsVideoFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && VideoExtensions.Contains(ext);
    }
}
