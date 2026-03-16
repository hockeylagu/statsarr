using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class RadarrService : IRadarrService
{
    private readonly IRadarrClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<RadarrService> _logger;

    public RadarrService(
        IRadarrClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<RadarrService> logger)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    public async Task SyncAllInstancesAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Starting Radarr sync for all instances...");
        var instances = await GetInstancesAsync(ct);
        foreach (var instance in instances)
        {
            await SyncInstanceAsync(instance.Id, ct);
        }
    }

    public async Task SyncInstanceAsync(int instanceId, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var instance = await db.RadarrInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("Radarr instance with ID {InstanceId} not found.", instanceId);
            return;
        }

        try
        {
            _logger.LogInformation("Syncing Radarr instance: {Name} ({Url})", instance.Name, instance.Url);

            var movies = await _client.GetMoviesAsync(instance.Url, instance.ApiKey, ct);
            var historyResponse = await _client.GetHistoryAsync(instance.Url, instance.ApiKey, 1000, ct);

            var now = DateTime.UtcNow;

            var movieRecords = movies.Select(m => new RadarrMovieRecord
            {
                RadarrMovieId = m.Id,
                Title = m.Title,
                Year = m.Year,
                Path = m.Path,
                TmdbId = m.TmdbId,
                RadarrInstanceId = instance.Id,
                LastUpdated = now
            }).ToList();

            var historyRecords = historyResponse.Records.Select(h => {
                string sourcePath = h.Data.TryGetValue("droppedPath", out var dp) && !string.IsNullOrEmpty(dp) 
                    ? dp 
                    : (h.SourceTitle ?? string.Empty);

                return new RadarrHistoryRecord
                {
                    RadarrHistoryId = h.Id,
                    MovieId = h.MovieId,
                    EventType = h.EventType,
                    SourcePath = sourcePath,
                    ImportedPath = h.Data.TryGetValue("importedPath", out var ip) ? ip : string.Empty,
                    Date = h.Date,
                    RadarrInstanceId = instance.Id,
                    LastUpdated = now
                };
            }).ToList();

            using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                // Clear existing records for this instance
                await db.RadarrMovieRecords
                    .Where(m => m.RadarrInstanceId == instance.Id)
                    .ExecuteDeleteAsync(ct);

                await db.RadarrHistoryRecords
                    .Where(h => h.RadarrInstanceId == instance.Id)
                    .ExecuteDeleteAsync(ct);

                // Add new records
                db.RadarrMovieRecords.AddRange(movieRecords);
                db.RadarrHistoryRecords.AddRange(historyRecords);

                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                _logger.LogInformation("Successfully synced {MovieCount} movies and {HistoryCount} history records from Radarr instance {Name}.", 
                    movieRecords.Count, historyRecords.Count, instance.Name);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(ct);
                _logger.LogError(ex, "Error updating database for Radarr instance {Name}", instance.Name);
                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error during sync for Radarr instance {Name}", instance.Name);
            throw;
        }
    }

    private string ApplyPathMapping(string path, RadarrInstance? instance)
    {
        if (string.IsNullOrEmpty(path) || instance == null || string.IsNullOrEmpty(instance.RemotePath) || string.IsNullOrEmpty(instance.LocalPath))
        {
            return path;
        }

        if (path.StartsWith(instance.RemotePath, StringComparison.OrdinalIgnoreCase))
        {
            var relative = path.Substring(instance.RemotePath.Length).TrimStart('/', '\\');
            return Path.Combine(instance.LocalPath, relative);
        }

        return path;
    }

    public async Task<List<RadarrInstance>> GetInstancesAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.RadarrInstances.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<RadarrMovieRecord>> GetMovieRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.RadarrMovieRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<RadarrHistoryRecord>> GetHistoryRecordsForMovieAsync(int instanceId, int movieId, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var instanceRecord = await db.RadarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);
        
        var records = await db.RadarrHistoryRecords
            .AsNoTracking()
            .Where(h => h.RadarrInstanceId == instanceId && h.MovieId == movieId)
            .OrderByDescending(h => h.Date)
            .ToListAsync(ct);

        if (records.Any())
        {
            foreach (var record in records)
            {
                // Only map the source
                record.SourcePath = ApplyPathMapping(record.SourcePath, instanceRecord);
            }
            return records;
        }

        // Fetch from API if empty
        if (instanceRecord == null) return new List<RadarrHistoryRecord>();

        try
        {
            var historyResources = await _client.GetMovieHistoryAsync(instanceRecord.Url, instanceRecord.ApiKey, movieId, ct);
            var now = DateTime.UtcNow;

            var newRecords = historyResources.Select(h => {
                string sourcePath = h.Data.TryGetValue("droppedPath", out var dp) && !string.IsNullOrEmpty(dp) 
                    ? dp 
                    : (h.SourceTitle ?? string.Empty);

                return new RadarrHistoryRecord
                {
                    RadarrHistoryId = h.Id,
                    MovieId = h.MovieId,
                    EventType = h.EventType,
                    SourcePath = sourcePath,
                    ImportedPath = h.Data.TryGetValue("importedPath", out var ip) ? ip : string.Empty,
                    Date = h.Date,
                    RadarrInstanceId = instanceRecord.Id,
                    LastUpdated = now
                };
            }).ToList();

            if (newRecords.Any())
            {
                db.RadarrHistoryRecords.AddRange(newRecords);
                await db.SaveChangesAsync(ct);
            }

            foreach (var record in newRecords)
            {
                // Only map the source
                record.SourcePath = ApplyPathMapping(record.SourcePath, instanceRecord);
            }

            return newRecords;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history for movie {MovieId} in Radarr instance {InstanceId}", movieId, instanceId);
            return new List<RadarrHistoryRecord>();
        }
    }

    public async Task ClearAllMoviesAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        await db.RadarrMovieRecords.ExecuteDeleteAsync(ct);
        await db.RadarrHistoryRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("Successfully cleared all Radarr movies and history from the database.");
    }

    public async Task<RadarrLookupResult> GetMovieFileLookupAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var instances = await db.RadarrInstances.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        var movies = await db.RadarrMovieRecords.AsNoTracking().ToListAsync(ct);
        var history = await db.RadarrHistoryRecords.AsNoTracking()
            .Where(h => h.EventType == "downloadFolderImported")
            .OrderByDescending(h => h.Date)
            .ToListAsync(ct);

        var movieLookup = movies.ToDictionary(m => (m.RadarrMovieId, m.RadarrInstanceId));
        
        var latestImportPerMovie = history
            .GroupBy(h => (h.RadarrInstanceId, h.MovieId))
            .Select(g => g.First())
            .ToList();

        var result = new RadarrLookupResult();

        foreach (var h in latestImportPerMovie)
        {
            instances.TryGetValue(h.RadarrInstanceId, out var instance);
            var importedFileName = Path.GetFileName(h.ImportedPath);
            var sourceFileName = Path.GetFileName(h.SourcePath);

            if (!string.IsNullOrEmpty(importedFileName))
            {
                movieLookup.TryGetValue((h.MovieId, h.RadarrInstanceId), out var movie);
                
                // Only map the source in the history record
                h.SourcePath = ApplyPathMapping(h.SourcePath, instance);

                result.MovieByImportedFile[importedFileName] = (movie, h);

                // Populate the bridge map if the filenames differ
                if (!string.IsNullOrEmpty(sourceFileName) && !sourceFileName.Equals(importedFileName, StringComparison.OrdinalIgnoreCase))
                {
                    result.SourceToImportedMap[sourceFileName] = importedFileName;
                }
            }
        }

        return result;
    }
}
