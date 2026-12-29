using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Clients;
using Statsarr.Models;

namespace Statsarr.Services;

public class RadarrService : IRadarrService
{
    private readonly IRadarrClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<RadarrService> _logger;
    private readonly IMatchStore? _matchStore;

    public RadarrService(
        IRadarrClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<RadarrService> logger, IMatchStore? matchStore = null)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public async Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        var instances = await GetInstancesAsync(ct);
        progress?.Report(new SyncProgress { Operation = "Syncing all Radarr instances...", Total = instances.Count });
        var failures = new List<Exception>();
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            progress?.Report(new SyncProgress { Operation = $"Syncing {instance.Name}...", Current = i + 1, Total = instances.Count, Detail = instance.Name });
            try
            {
                await SyncInstanceAsync(instance.Id, forceFullSync, progress, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One unreachable instance must not keep the others out of date.
                failures.Add(new InvalidOperationException($"{instance.Name}: {SyncFailure.Describe(ex, "Radarr", instance.Url)}", ex));
            }
        }
        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(" ", failures.Select(f => f.Message)), new AggregateException(failures));
    }

    public async Task SyncInstanceAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        using var turn = await SyncTurn.TakeAsync($"radarr {instanceId}", progress, ct);
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = _dbContextFactory.CreateDbContext();
        var instance = await db.RadarrInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("Radarr instance with ID {InstanceId} not found.", instanceId);
            return;
        }

        try
        {
            _logger.Log(QuickSync.LogLevel, "Starting synchronization for Radarr instance: {Name} ({Url})", instance.Name, instance.Url);
            var now = DateTime.UtcNow;

            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing movies...", Detail = instance.Name });
            var movies = await _client.GetMoviesAsync(instance.Url, instance.ApiKey, ct);
            var existingMovies = await db.RadarrMovieRecords
                .Where(m => m.RadarrInstanceId == instance.Id)
                .ToDictionaryAsync(m => m.RadarrMovieId, ct);
            if (movies.Count == 0 && existingMovies.Count > 0)
                throw new InvalidDataException("Radarr returned no movies. Existing data was kept.");

            foreach (var m in movies)
            {
                if (!existingMovies.Remove(m.Id, out var record))
                {
                    record = new RadarrMovieRecord { RadarrMovieId = m.Id, RadarrInstanceId = instance.Id };
                    db.RadarrMovieRecords.Add(record);
                }
                record.Title = m.Title ?? "";
                record.OtherTitles = ArrTitleResource.Join(m.AlternateTitles, m.OriginalTitle);
                record.Year = m.Year;
                record.Path = m.Path ?? "";
                record.TmdbId = m.TmdbId;
                record.TagIds = m.Tags == null ? record.TagIds : string.Join(",", m.Tags);
                record.Monitored = m.Monitored;
                record.Status = m.Status;
                record.WantedSince = new[] { new[] { m.DigitalRelease, m.PhysicalRelease }.Min(), m.Added }.Max();
                record.FileId = m.MovieFile?.Id;
                record.FilePath = m.MovieFile?.Path;
                record.LastUpdated = now;
            }
            // One that is still listed was only added again, or Radarr was rebuilt and numbers them differently.
            var listed = movies.Select(m => m.TmdbId).Where(id => id > 0).ToHashSet();
            // Without a last sync, what is stored can come from another server. Nothing was removed then.
            var gone = existingMovies.Values.Where(m => instance.LastSync != null && !listed.Contains(m.TmdbId)).ToList();
            db.RemovedTitles.AddRange(gone.Select(m => new RemovedTitleRecord
            {
                Key = RemovedTitleRecord.KeyOf(true, m.TmdbId), Title = m.Title, Year = m.Year > 0 ? m.Year : null, IsMovie = true,
                App = RemovedTitleRecord.Radarr, Instance = instance.Name, HadFiles = m.FilePath != null,
                LastSeenAt = instance.LastSync ?? m.LastUpdated, RemovedAt = now
            }));
            // Their history is deleted with them.
            db.RadarrMovieRecords.RemoveRange(existingMovies.Values);
            await db.SaveChangesAsync(ct);
            foreach (var m in gone) _logger.LogInformation("No longer in Radarr {Instance}: {Title}", instance.Name, m.Title);
            db.ChangeTracker.Clear();

            var movieIds = await db.RadarrMovieRecords
                .Where(m => m.RadarrInstanceId == instance.Id)
                .ToDictionaryAsync(m => m.RadarrMovieId, m => m.Id, ct);

            // Download IDs were not always stored, and an incremental sync never revisits old events.
            var fullHistory = forceFullSync || instance.LastSync == null
                || !await db.RadarrHistoryRecords.AnyAsync(h => h.RadarrInstanceId == instance.Id && h.DownloadId != null, ct);
            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Detail = instance.Name });
            var historyCount = 0;
            if (fullHistory)
            {
                for (int page = 1; ; page++)
                {
                    var response = await _client.GetHistoryAsync(instance.Url, instance.ApiKey, page, 1000, ct);
                    if (response?.Records is not { Count: > 0 } records) break;
                    await SaveHistoryAsync(db, instance.Id, records, movieIds, now, ct);
                    historyCount += records.Count;
                    progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Current = historyCount, Total = response.TotalRecords, Detail = instance.Name });
                    if (historyCount >= response.TotalRecords) break;
                }
                // Every event still in Radarr was just updated.
                // Untouched events are only written in a full sync, so their dates can't tell in a quick one.
                if (QuickSync.Current == null) await db.RadarrHistoryRecords.Where(h => h.RadarrInstanceId == instance.Id && h.LastUpdated < now).ExecuteDeleteAsync(ct);
            }
            else
            {
                var records = await _client.GetHistorySinceAsync(instance.Url, instance.ApiKey, instance.LastSync!.Value.AddHours(-1), ct);
                await SaveHistoryAsync(db, instance.Id, records, movieIds, now, ct);
                historyCount = records.Count;
            }

            // Written separately: the sync clears tracked entities as it goes.
            var synced = await db.RadarrInstances.FindAsync([instanceId], ct);
            if (synced != null)
            {
                synced.LastSyncAttempt = DateTime.UtcNow;
                synced.LastSyncError = null;
                synced.LastSync = now;
                await db.SaveChangesAsync(ct);
            }

            _logger.Log(QuickSync.LogLevel, "Successfully synced Radarr instance {Name}: {MovieCount} movies, {HistoryCount} history records.",
                instance.Name, movies.Count, historyCount);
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
                    failed.LastSyncError = SyncFailure.Describe(ex, "Radarr", failed.Url);
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
    }

    private static async Task SaveHistoryAsync(AppDbContext db, int instanceId, List<RadarrHistoryResource> history,
        Dictionary<int, int> recordIds, DateTime now, CancellationToken ct)
    {
        foreach (var chunk in history.Chunk(1000))
        {
            var ids = chunk.Select(h => h.Id).ToList();
            var existing = await db.RadarrHistoryRecords
                .Where(h => h.RadarrInstanceId == instanceId && ids.Contains(h.RadarrHistoryId))
                .ToDictionaryAsync(h => h.RadarrHistoryId, ct);
            foreach (var h in chunk)
            {
                if (!existing.TryGetValue(h.Id, out var record))
                {
                    record = new RadarrHistoryRecord { RadarrHistoryId = h.Id, RadarrInstanceId = instanceId };
                    existing[h.Id] = record;
                    db.RadarrHistoryRecords.Add(record);
                }
                Map(record, h, recordIds.TryGetValue(h.MovieId, out var id) ? id : null, now);
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private static void Map(RadarrHistoryRecord record, RadarrHistoryResource h, int? recordId, DateTime now)
    {
        record.MovieId = h.MovieId;
        record.EventType = h.EventType;
        (record.SourcePath, record.ImportedPath, record.FileId) = ArrHistory.Read(h.EventType, h.SourceTitle, h.Data);
        record.DownloadId = h.DownloadId;
        record.Date = h.Date;
        record.LastUpdated = now;
        record.RadarrMovieRecordId = recordId;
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
            .FirstOrDefaultAsync(m => m.RadarrMovieId == movieId && (instanceId == 0 || m.RadarrInstanceId == instanceId), ct);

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

                var record = new RadarrHistoryRecord { RadarrHistoryId = h.Id, RadarrInstanceId = instanceRecord.Id };
                Map(record, h, movieRecord?.Id, now);
                newRecords.Add(record);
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
        _logger.LogInformation("Added Radarr {Name}", instance.Name);
    }

    public async Task UpdateInstanceAsync(RadarrInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var stored = await db.RadarrInstances.FindAsync([instance.Id], ct);
        if (stored == null) return;
        // Another address can be another server, so read everything again. Sync results stay as they are otherwise.
        if (stored.Url != instance.Url) stored.LastSync = null;
        (stored.Name, stored.Url, stored.WebUrl, stored.ApiKey, stored.RemotePath, stored.LocalPath) =
            (instance.Name, instance.Url, instance.WebUrl, instance.ApiKey, instance.RemotePath, instance.LocalPath);
        var changed = ChangedSettings.Of(db.Entry(stored));
        await db.SaveChangesAsync(ct);
        if (changed.Length > 0) _logger.LogInformation("Changed Radarr {Name}: {Settings}", stored.Name, changed);
    }

    public async Task DeleteInstanceAsync(int id, CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var instance = await db.RadarrInstances.FindAsync(new object[] { id }, ct);
        if (instance != null)
        {
            db.RadarrInstances.Remove(instance);
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Removed Radarr {Name}", instance.Name);
        }
    }

    public async Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        try
        {
            var systemStatus = await _client.GetSystemStatusAsync(url, apiKey, ct);
            // Radarr and Sonarr answer the same questions, so the right key is not enough.
            return systemStatus == null || systemStatus.AppName is { Length: > 0 } name && name != "Radarr"
                ? SyncFailure.WrongApp("Radarr", SyncFailure.Address(url)) : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Error testing Radarr connection for URL: {Url}", url);
            return SyncFailure.Describe(ex, "Radarr", url);
        }
    }

    public async Task ClearAllMoviesAsync(CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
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
        var history = (await db.RadarrHistoryRecords.AsNoTracking()
            .Where(h => h.RadarrMovieRecordId != null && (h.EventType == ArrHistory.Imported || h.EventType == ArrHistory.MovieRenamed))
            .ToListAsync(ct))
            .ToLookup(h => h.RadarrMovieRecordId!.Value);

        var result = new RadarrLookupResult { AllMovies = allMovies };
        foreach (var movie in allMovies)
        {
            var (fileName, downloadId, record) = ArrHistory.Resolve(history[movie.Id], movie.FileId, movie.FilePath, result.SourceToImportedMap);
            if (fileName == null) continue;

            if (record != null)
            {
                instances.TryGetValue(movie.RadarrInstanceId, out var instance);
                record.SourcePath = ApplyPathMapping(record.SourcePath, instance);
                record.RadarrMovieRecord = movie;
                record.RadarrInstance = movie.RadarrInstance;
            }
            result.MovieByImportedFile[fileName] = (movie, record);
            if (downloadId != null) result.DownloadIdToImportedFile[downloadId] = fileName;
        }
        return result;
    }
}
