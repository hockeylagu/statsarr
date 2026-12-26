using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Clients;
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

    public async Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting synchronization for all Radarr instances...");
        var instances = await GetInstancesAsync(ct);
        progress?.Report(new SyncProgress { Operation = "Syncing all Radarr instances...", Total = instances.Count });
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            progress?.Report(new SyncProgress { Operation = $"Syncing {instance.Name}...", Current = i + 1, Total = instances.Count, Detail = instance.Name });
            await SyncInstanceAsync(instance.Id, forceFullSync, progress, ct);
        }
    }

    public async Task SyncInstanceAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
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
            _logger.LogInformation("Starting synchronization for Radarr instance: {Name} ({Url})", instance.Name, instance.Url);
            var now = DateTime.UtcNow;

            int totalSynced = 0;
            int movieRecordsCount = 0;

            if (forceFullSync || instance.LastSync == null)
            {
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching movies...", Detail = instance.Name });

                var movies = await _client.GetMoviesAsync(instance.Url, instance.ApiKey, ct);

                // Upsert Movies
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing movies...", Total = movies.Count, Detail = instance.Name });
                var existingMovies = await db.RadarrMovieRecords
                    .Where(m => m.RadarrInstanceId == instance.Id)
                    .ToDictionaryAsync(m => m.RadarrMovieId, ct);

                var movieRecords = new List<RadarrMovieRecord>();
                foreach (var m in movies)
                {
                    if (existingMovies.TryGetValue(m.Id, out var existing))
                    {
                        existing.Title = m.Title;
                        existing.Year = m.Year;
                        existing.Path = m.Path;
                        existing.TmdbId = m.TmdbId;
                        existing.TagIds = m.Tags == null ? existing.TagIds : string.Join(",", m.Tags);
                        existing.Monitored = m.Monitored;
                        existing.LastUpdated = now;
                        movieRecords.Add(existing);
                        existingMovies.Remove(m.Id);
                    }
                    else
                    {
                        var @new = new RadarrMovieRecord
                        {
                            RadarrMovieId = m.Id,
                            Title = m.Title,
                            Year = m.Year,
                            Path = m.Path,
                            TmdbId = m.TmdbId,
                            TagIds = m.Tags == null ? null : string.Join(",", m.Tags),
                            Monitored = m.Monitored,
                            RadarrInstanceId = instance.Id,
                            LastUpdated = now
                        };
                        db.RadarrMovieRecords.Add(@new);
                        movieRecords.Add(@new);
                    }
                }

                // Remove movies no longer in Radarr
                if (existingMovies.Any())
                {
                    var movieIds = existingMovies.Values.Select(m => m.Id).ToList();
                    await db.RadarrHistoryRecords
                        .Where(h => h.RadarrMovieRecordId != null && movieIds.Contains(h.RadarrMovieRecordId.Value))
                        .ExecuteDeleteAsync(ct);
                    db.RadarrMovieRecords.RemoveRange(existingMovies.Values);
                }

                await db.SaveChangesAsync(ct);
                movieRecordsCount = movieRecords.Count;

                // Fetch and Upsert History (Paginated)
                var movieLookup = movieRecords.ToDictionary(m => m.RadarrMovieId);
                int page = 1;
                int pageSize = 1000;
                bool hasMore = true;

                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Detail = "Fetching pages..." });
                while (hasMore)
                {
                    progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Detail = $"Page {page}" });
                    var historyResponse = await _client.GetHistoryAsync(instance.Url, instance.ApiKey, page, pageSize, ct);
                    if (historyResponse.Records == null || !historyResponse.Records.Any())
                    {
                        break;
                    }

                    var historyIds = historyResponse.Records.Select(h => h.Id).ToList();
                    var existingHistory = await db.RadarrHistoryRecords
                        .Where(h => h.RadarrInstanceId == instance.Id && historyIds.Contains(h.RadarrHistoryId))
                        .ToDictionaryAsync(h => h.RadarrHistoryId, ct);

                    foreach (var h in historyResponse.Records)
                    {
                        string sourcePath;
                        string importedPath;

                        if (h.EventType == "movieFileRenamed")
                        {
                            sourcePath = h.Data.TryGetValue("sourcePath", out var sp) ? sp : string.Empty;
                            importedPath = h.Data.TryGetValue("path", out var p) ? p : string.Empty;
                        }
                        else
                        {
                            sourcePath = h.Data.TryGetValue("droppedPath", out var dp) && !string.IsNullOrEmpty(dp)
                                ? dp
                                : (h.SourceTitle ?? string.Empty);
                            importedPath = h.Data.TryGetValue("importedPath", out var ip) ? ip : string.Empty;
                        }

                        movieLookup.TryGetValue(h.MovieId, out var movieRecord);

                        if (existingHistory.TryGetValue(h.Id, out var existing))
                        {
                            existing.MovieId = h.MovieId;
                            existing.EventType = h.EventType;
                            existing.SourcePath = sourcePath;
                            existing.ImportedPath = importedPath;
                            existing.DownloadId = h.DownloadId;
                            existing.Date = h.Date;
                            existing.LastUpdated = now;
                            existing.RadarrMovieRecordId = movieRecord?.Id;
                        }
                        else
                        {
                            db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
                            {
                                RadarrHistoryId = h.Id,
                                MovieId = h.MovieId,
                                EventType = h.EventType,
                                SourcePath = sourcePath,
                                ImportedPath = importedPath,
                                DownloadId = h.DownloadId,
                                Date = h.Date,
                                RadarrInstanceId = instance.Id,
                                LastUpdated = now,
                                RadarrMovieRecordId = movieRecord?.Id
                            });
                        }
                    }

                    await db.SaveChangesAsync(ct);
                    totalSynced += historyResponse.Records.Count;
                    hasMore = totalSynced < historyResponse.TotalRecords && historyResponse.Records.Count == pageSize;
                    page++;
                }
            }
            else
            {
                // Delta Sync: refresh single-call movie catalog so Monitored, TagIds, and deletions stay accurate,
                // then use GET /api/v3/history/since for incremental history.
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing movie catalog...", Detail = instance.Name });
                var catalogMovies = await _client.GetMoviesAsync(instance.Url, instance.ApiKey, ct);
                bool catalogSynced = catalogMovies != null && catalogMovies.Count > 0;
                if (catalogSynced)
                {
                    var existingMovies = await db.RadarrMovieRecords
                        .Where(m => m.RadarrInstanceId == instance.Id)
                        .ToDictionaryAsync(m => m.RadarrMovieId, ct);

                    foreach (var m in catalogMovies!)
                    {
                        if (existingMovies.TryGetValue(m.Id, out var existing))
                        {
                            existing.Title = m.Title;
                            existing.Year = m.Year;
                            existing.Path = m.Path;
                            existing.TmdbId = m.TmdbId;
                            existing.TagIds = m.Tags == null ? existing.TagIds : string.Join(",", m.Tags);
                            existing.Monitored = m.Monitored;
                            existing.LastUpdated = now;
                            existingMovies.Remove(m.Id);
                        }
                        else
                        {
                            db.RadarrMovieRecords.Add(new RadarrMovieRecord
                            {
                                RadarrMovieId = m.Id,
                                Title = m.Title,
                                Year = m.Year,
                                Path = m.Path,
                                TmdbId = m.TmdbId,
                                TagIds = m.Tags == null ? null : string.Join(",", m.Tags),
                                Monitored = m.Monitored,
                                RadarrInstanceId = instance.Id,
                                LastUpdated = now
                            });
                        }
                    }

                    if (existingMovies.Any())
                    {
                        var movieIds = existingMovies.Values.Select(m => m.Id).ToList();
                        await db.RadarrHistoryRecords
                            .Where(h => h.RadarrMovieRecordId != null && movieIds.Contains(h.RadarrMovieRecordId.Value))
                            .ExecuteDeleteAsync(ct);
                        db.RadarrMovieRecords.RemoveRange(existingMovies.Values);
                    }

                    await db.SaveChangesAsync(ct);
                }

                var thresholdDate = instance.LastSync?.AddHours(-1) ?? DateTime.MinValue;
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing new history...", Detail = "Polling new events..." });

                var newHistory = await _client.GetHistorySinceAsync(instance.Url, instance.ApiKey, thresholdDate, ct);
                if (newHistory.Any())
                {
                    if (!catalogSynced)
                    {
                        // Fallback when catalog wasn't returned: fetch only referenced movies
                        var uniqueMovieIds = newHistory.Select(h => h.MovieId).Distinct().ToList();
                        progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching referenced movies...", Total = uniqueMovieIds.Count, Detail = instance.Name });

                        int currentIdx = 0;
                        foreach (var mId in uniqueMovieIds)
                        {
                            currentIdx++;
                            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching movie details...", Current = currentIdx, Total = uniqueMovieIds.Count, Detail = $"Movie ID {mId}" });

                            var m = await _client.GetMovieByIdAsync(instance.Url, instance.ApiKey, mId, ct);
                            if (m == null) continue;

                            var existingM = await db.RadarrMovieRecords
                                .FirstOrDefaultAsync(x => x.RadarrInstanceId == instance.Id && x.RadarrMovieId == mId, ct);

                            if (existingM != null)
                            {
                                existingM.Title = m.Title;
                                existingM.Year = m.Year;
                                existingM.Path = m.Path;
                                existingM.TmdbId = m.TmdbId;
                                existingM.TagIds = m.Tags == null ? existingM.TagIds : string.Join(",", m.Tags);
                                existingM.Monitored = m.Monitored;
                                existingM.LastUpdated = now;
                            }
                            else
                            {
                                db.RadarrMovieRecords.Add(new RadarrMovieRecord
                                {
                                    RadarrMovieId = m.Id,
                                    Title = m.Title,
                                    Year = m.Year,
                                    Path = m.Path,
                                    TmdbId = m.TmdbId,
                                    TagIds = m.Tags == null ? null : string.Join(",", m.Tags),
                                    Monitored = m.Monitored,
                                    RadarrInstanceId = instance.Id,
                                    LastUpdated = now
                                });
                            }

                            await db.SaveChangesAsync(ct);
                        }
                    }

                    // Pre-fetch all movie records for this instance so we can quickly link them
                    var movieLookup = await db.RadarrMovieRecords
                        .Where(m => m.RadarrInstanceId == instance.Id)
                        .ToDictionaryAsync(m => m.RadarrMovieId, ct);

                    // Insert or update history records
                    var historyIds = newHistory.Select(h => h.Id).ToList();
                    var existingHistory = await db.RadarrHistoryRecords
                        .Where(h => h.RadarrInstanceId == instance.Id && historyIds.Contains(h.RadarrHistoryId))
                        .ToDictionaryAsync(h => h.RadarrHistoryId, ct);

                    foreach (var h in newHistory)
                    {
                        string sourcePath;
                        string importedPath;

                        if (h.EventType == "movieFileRenamed")
                        {
                            sourcePath = h.Data.TryGetValue("sourcePath", out var sp) ? sp : string.Empty;
                            importedPath = h.Data.TryGetValue("path", out var p) ? p : string.Empty;
                        }
                        else
                        {
                            sourcePath = h.Data.TryGetValue("droppedPath", out var dp) && !string.IsNullOrEmpty(dp)
                                ? dp
                                : (h.SourceTitle ?? string.Empty);
                            importedPath = h.Data.TryGetValue("importedPath", out var ip) ? ip : string.Empty;
                        }

                        movieLookup.TryGetValue(h.MovieId, out var movieRecord);

                        if (existingHistory.TryGetValue(h.Id, out var existing))
                        {
                            existing.MovieId = h.MovieId;
                            existing.EventType = h.EventType;
                            existing.SourcePath = sourcePath;
                            existing.ImportedPath = importedPath;
                            existing.DownloadId = h.DownloadId;
                            existing.Date = h.Date;
                            existing.LastUpdated = now;
                            existing.RadarrMovieRecordId = movieRecord?.Id;
                        }
                        else
                        {
                            db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
                            {
                                RadarrHistoryId = h.Id,
                                MovieId = h.MovieId,
                                EventType = h.EventType,
                                SourcePath = sourcePath,
                                ImportedPath = importedPath,
                                DownloadId = h.DownloadId,
                                Date = h.Date,
                                RadarrInstanceId = instance.Id,
                                LastUpdated = now,
                                RadarrMovieRecordId = movieRecord?.Id
                            });
                        }
                    }

                    await db.SaveChangesAsync(ct);
                    totalSynced = newHistory.Count;
                }

                movieRecordsCount = await db.RadarrMovieRecords.CountAsync(m => m.RadarrInstanceId == instance.Id, ct);
            }

            instance.LastSyncAttempt = DateTime.UtcNow;
            instance.LastSyncError = null;
            instance.LastSync = now;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation("Successfully synced Radarr instance {Name}: {MovieCount} movies, {HistoryCount} history records.",
                instance.Name, movieRecordsCount, totalSynced);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during synchronization for Radarr instance {Name}", instance.Name);
            if (!ct.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.RadarrInstances.FindAsync(instanceId);
                if (failed != null)
                {
                    failed.LastSyncAttempt = DateTime.UtcNow;
                    failed.LastSyncError = ex.GetType().Name;
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
    }

    private string ApplyPathMapping(string path, RadarrInstance? instance)
    {
        if (string.IsNullOrEmpty(path) || instance == null || string.IsNullOrEmpty(instance.RemotePath) || string.IsNullOrEmpty(instance.LocalPath))
        {
            return path;
        }

        // Normalize both to forward slashes for comparison
        var normalizedPath = path.Replace('\\', '/');
        var normalizedRemote = instance.RemotePath.Replace('\\', '/').TrimEnd('/');
        
        // Check if it starts with the remote path AND is followed by a directory separator or nothing
        if (normalizedPath.StartsWith(normalizedRemote, StringComparison.OrdinalIgnoreCase))
        {
            if (normalizedPath.Length == normalizedRemote.Length || normalizedPath[normalizedRemote.Length] == '/')
            {
                var relative = normalizedPath.Substring(normalizedRemote.Length).TrimStart('/');
                return Path.Combine(instance.LocalPath, relative);
            }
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
        return await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance).ToListAsync(ct);
    }

    public async Task<List<RadarrHistoryRecord>> GetHistoryRecordsForMovieAsync(int instanceId, int movieId, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var instanceRecord = await db.RadarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);

        var movieRecord = await db.RadarrMovieRecords
            .AsNoTracking()
            .Include(m => m.HistoryRecords)
            .FirstOrDefaultAsync(m => m.RadarrInstanceId == instanceId || (instanceId == 0 && m.RadarrMovieId == movieId), ct);

        if (instanceId == 0 && movieRecord != null)
        {
            instanceId = movieRecord.RadarrInstanceId;
        }

        instanceRecord ??= await db.RadarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);

        var records = movieRecord?.HistoryRecords
            .OrderByDescending(h => h.Date)
            .ToList() ?? new List<RadarrHistoryRecord>();

        if (records.Any())
        {
            foreach (var record in records)
            {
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

            var historyIds = historyResources.Select(h => h.Id).ToList();
            var existingHistoryIds = await db.RadarrHistoryRecords
                .Where(h => h.RadarrInstanceId == instanceId && historyIds.Contains(h.RadarrHistoryId))
                .Select(h => h.RadarrHistoryId)
                .ToListAsync(ct);

            var newRecords = new List<RadarrHistoryRecord>();
            foreach (var h in historyResources)
            {
                if (existingHistoryIds.Contains(h.Id)) continue;

                string sourcePath = h.Data.TryGetValue("droppedPath", out var dp) && !string.IsNullOrEmpty(dp)
                    ? dp
                    : (h.SourceTitle ?? string.Empty);

                newRecords.Add(new RadarrHistoryRecord
                {
                    RadarrHistoryId = h.Id,
                    MovieId = h.MovieId,
                    EventType = h.EventType,
                    SourcePath = sourcePath,
                    ImportedPath = h.Data.TryGetValue("importedPath", out var ip) ? ip : string.Empty,
                    DownloadId = h.DownloadId,
                    Date = h.Date,
                    RadarrInstanceId = instanceRecord.Id,
                    LastUpdated = now,
                    RadarrMovieRecordId = movieRecord?.Id
                });
            }

            if (newRecords.Any())
            {
                db.RadarrHistoryRecords.AddRange(newRecords);
                await db.SaveChangesAsync(ct);
            }

            foreach (var record in newRecords)
            {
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

    public async Task AddInstanceAsync(RadarrInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.RadarrInstances.Add(instance);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateInstanceAsync(RadarrInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.RadarrInstances.Update(instance);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteInstanceAsync(int id, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var instance = await db.RadarrInstances.FindAsync(new object[] { id }, ct);
        if (instance != null)
        {
            db.RadarrInstances.Remove(instance);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        try
        {
            var systemStatus = await _client.GetSystemStatusAsync(url, apiKey, ct);
            return systemStatus != null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing Radarr connection for URL: {Url}", url);
            return false;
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
        var allMovies = await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance).ToListAsync(ct);
        var history = await db.RadarrHistoryRecords.AsNoTracking()
            .Include(h => h.RadarrMovieRecord)
            .Include(h => h.RadarrInstance)
            .Where(h => h.RadarrMovieRecordId != null && (h.EventType == "downloadFolderImported" || h.EventType == "movieFileRenamed"))
            .OrderByDescending(h => h.Date)
            .ToListAsync(ct);

        var historyByMovie = history
            .GroupBy(h => (h.RadarrInstanceId, h.MovieId))
            .ToDictionary(g => g.Key, g => g.OrderBy(h => h.Date).ToList());

        var result = new RadarrLookupResult
        {
            AllMovies = allMovies
        };

        foreach (var movieGroup in historyByMovie.Values)
        {
            var instanceId = movieGroup.First().RadarrInstanceId;
            instances.TryGetValue(instanceId, out var instance);

            string? currentOriginalFileName = null;
            string? currentImportedFileName = null;
            string? currentDownloadId = null;
            RadarrHistoryRecord? lastRecord = null;

            foreach (var h in movieGroup)
            {
                var sourceFileName = Path.GetFileName(h.SourcePath);
                var importedFileName = Path.GetFileName(h.ImportedPath);

                if (h.EventType == "downloadFolderImported")
                {
                    currentOriginalFileName = sourceFileName;
                    currentImportedFileName = importedFileName;
                    if (!string.IsNullOrWhiteSpace(h.DownloadId))
                        currentDownloadId = h.DownloadId;
                    lastRecord = h;
                }
                else if (h.EventType == "movieFileRenamed")
                {
                    if (!string.IsNullOrEmpty(importedFileName))
                        currentImportedFileName = importedFileName;
                    lastRecord = h;
                }

                if (!string.IsNullOrEmpty(currentOriginalFileName) && !string.IsNullOrEmpty(currentImportedFileName))
                {
                    if (!currentOriginalFileName.Equals(currentImportedFileName, StringComparison.OrdinalIgnoreCase))
                        result.SourceToImportedMap[currentOriginalFileName] = currentImportedFileName;
                    else
                        result.SourceToImportedMap.Remove(currentOriginalFileName);
                }

                if (!string.IsNullOrEmpty(sourceFileName) && !string.IsNullOrEmpty(currentImportedFileName))
                {
                    if (!sourceFileName.Equals(currentImportedFileName, StringComparison.OrdinalIgnoreCase))
                        result.SourceToImportedMap[sourceFileName] = currentImportedFileName;
                    else
                        result.SourceToImportedMap.Remove(sourceFileName);
                }
            }

            if (!string.IsNullOrEmpty(currentImportedFileName) && lastRecord != null)
            {
                var movie = lastRecord.RadarrMovieRecord;
                if (movie != null) movie.RadarrInstance = lastRecord.RadarrInstance;

                lastRecord.SourcePath = ApplyPathMapping(lastRecord.SourcePath, instance);

                result.MovieByImportedFile[currentImportedFileName] = (movie, lastRecord);

                if (!string.IsNullOrWhiteSpace(currentDownloadId))
                {
                    result.DownloadIdToImportedFile[currentDownloadId] = currentImportedFileName;
                }
            }
        }

        return result;
    }
}
