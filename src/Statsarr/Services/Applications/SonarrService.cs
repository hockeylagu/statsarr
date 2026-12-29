using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Clients;
using Statsarr.Models;

namespace Statsarr.Services;

public class SonarrService : ISonarrService
{
    private readonly ISonarrClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<SonarrService> _logger;
    private readonly IMatchStore? _matchStore;

    public SonarrService(
        ISonarrClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<SonarrService> logger, IMatchStore? matchStore = null)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default) =>
        SyncAllAsync(forceFullSync, false, progress, ct);

    public Task RefreshAllInstancesAsync(CancellationToken ct = default) => SyncAllAsync(false, true, null, ct);

    private async Task SyncAllAsync(bool forceFullSync, bool quick, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var instances = await GetInstancesAsync(ct);
        progress?.Report(new SyncProgress { Operation = "Syncing all Sonarr instances...", Total = instances.Count });
        var failures = new List<Exception>();
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            progress?.Report(new SyncProgress { Operation = $"Syncing {instance.Name}...", Current = i + 1, Total = instances.Count, Detail = instance.Name });
            try
            {
                await SyncAsync(instance.Id, forceFullSync, quick, progress, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One unreachable instance must not keep the others out of date.
                failures.Add(new InvalidOperationException($"{instance.Name}: {SyncFailure.Describe(ex, "Sonarr", instance.Url)}", ex));
            }
        }
        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(" ", failures.Select(f => f.Message)), new AggregateException(failures));
    }

    public Task SyncInstanceAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default) =>
        SyncAsync(instanceId, forceFullSync, false, progress, ct);

    private async Task SyncAsync(int instanceId, bool forceFullSync, bool quick, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        using var turn = await SyncTurn.TakeAsync($"sonarr {instanceId}", progress, ct);
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = _dbContextFactory.CreateDbContext();
        var instance = await db.SonarrInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("Sonarr instance with ID {InstanceId} not found.", instanceId);
            return;
        }

        try
        {
            _logger.Log(QuickSync.LogLevel, "Starting synchronization for Sonarr instance: {Name} ({Url})", instance.Name, instance.Url);
            var now = DateTime.UtcNow;

            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing series...", Detail = instance.Name });
            var series = await _client.GetSeriesAsync(instance.Url, instance.ApiKey, ct);
            var existingSeries = await db.SonarrSeriesRecords
                .Where(s => s.SonarrInstanceId == instance.Id)
                .ToDictionaryAsync(s => s.SonarrSeriesId, ct);
            if (series.Count == 0 && existingSeries.Count > 0)
                throw new InvalidDataException("Sonarr returned no series. Existing data was kept.");

            var seriesRecords = new List<SonarrSeriesRecord>();
            foreach (var s in series)
            {
                if (!existingSeries.Remove(s.Id, out var record))
                {
                    record = new SonarrSeriesRecord { SonarrSeriesId = s.Id, SonarrInstanceId = instance.Id };
                    db.SonarrSeriesRecords.Add(record);
                }
                record.Title = s.Title ?? "";
                record.OtherTitles = ArrTitleResource.Join(s.AlternateTitles);
                record.TitleSlug = s.TitleSlug;
                record.Status = s.Status;
                record.Year = s.Year;
                record.Path = s.Path ?? "";
                record.TvdbId = s.TvdbId;
                record.TagIds = s.Tags == null ? record.TagIds : string.Join(",", s.Tags);
                record.SetMonitoring(s);
                record.LastUpdated = now;
                seriesRecords.Add(record);
            }
            // One that is still listed was only added again, or Sonarr was rebuilt and numbers them differently.
            var listed = series.Select(s => s.TvdbId).Where(id => id > 0).ToHashSet();
            // Without a last sync, what is stored can come from another server. Nothing was removed then.
            var gone = existingSeries.Values.Where(s => instance.LastSync != null && !listed.Contains(s.TvdbId)).ToList();
            var goneIds = gone.Select(s => s.Id).ToList();
            var withFiles = goneIds.Count == 0 ? [] : (await db.SonarrEpisodeRecords.Where(e => goneIds.Contains(e.SonarrSeriesRecordId) && e.FilePath != null)
                .Select(e => e.SonarrSeriesRecordId).Distinct().ToListAsync(ct)).ToHashSet();
            db.RemovedTitles.AddRange(gone.Select(s => new RemovedTitleRecord
            {
                Key = RemovedTitleRecord.KeyOf(false, s.TvdbId), Title = s.Title, Year = s.Year > 0 ? s.Year : null,
                App = RemovedTitleRecord.Sonarr, Instance = instance.Name, HadFiles = withFiles.Contains(s.Id),
                LastSeenAt = instance.LastSync ?? s.LastUpdated, RemovedAt = now
            }));
            // Their episodes and history are deleted with them.
            db.SonarrSeriesRecords.RemoveRange(existingSeries.Values);
            await db.SaveChangesAsync(ct);
            foreach (var s in gone) _logger.LogInformation("No longer in Sonarr {Instance}: {Title}", instance.Name, s.Title);
            db.ChangeTracker.Clear();

            // Sonarr only lists episodes per series. A full sync reads them all: some edits show neither in the series nor in the history.
            var episodeKeys = series.ToDictionary(s => s.Id, s => s.EpisodesKey);
            List<SonarrHistoryResource>? recent = null;
            if (quick && instance.LastSync is { } lastSync)
            {
                recent = await _client.GetHistorySinceAsync(instance.Url, instance.ApiKey, lastSync.AddHours(-1), ct);
                var inHistory = recent.Select(h => h.SeriesId).ToHashSet();
                seriesRecords.RemoveAll(s => s.EpisodesKey == episodeKeys[s.SonarrSeriesId] && !inHistory.Contains(s.SonarrSeriesId));
            }
            int done = 0;
            foreach (var batch in seriesRecords.Chunk(20))
            {
                // Mostly waiting for answers, so a few at once is much faster. More than that only slows Sonarr down.
                var episodes = new Dictionary<int, List<SonarrEpisodeResource>>();
                await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (seriesRecord, token) =>
                {
                    var found = await _client.GetEpisodesAsync(instance.Url, instance.ApiKey, seriesRecord.SonarrSeriesId, token);
                    lock (episodes) episodes[seriesRecord.Id] = found;
                });

                var ids = batch.Select(s => s.Id).ToList();
                var existing = (await db.SonarrEpisodeRecords.Where(e => ids.Contains(e.SonarrSeriesRecordId)).ToListAsync(ct))
                    .ToLookup(e => e.SonarrSeriesRecordId);
                foreach (var (seriesId, found) in episodes)
                {
                    var existingEpisodes = existing[seriesId].ToDictionary(e => e.SonarrEpisodeId);
                    foreach (var e in found)
                    {
                        if (!existingEpisodes.Remove(e.Id, out var record))
                        {
                            record = new SonarrEpisodeRecord { SonarrEpisodeId = e.Id, SonarrSeriesRecordId = seriesId };
                            db.SonarrEpisodeRecords.Add(record);
                        }
                        Map(record, e);
                    }
                    db.SonarrEpisodeRecords.RemoveRange(existingEpisodes.Values);
                }
                foreach (var read in await db.SonarrSeriesRecords.Where(s => ids.Contains(s.Id)).ToListAsync(ct))
                    read.EpisodesKey = episodeKeys[read.SonarrSeriesId];
                // Only what changed gets a new date, so the rest isn't written again.
                foreach (var entry in db.ChangeTracker.Entries<SonarrEpisodeRecord>())
                    if (entry.State is EntityState.Added or EntityState.Modified) entry.Entity.LastUpdated = now;
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();

                done += batch.Length;
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing episodes...", Current = done, Total = seriesRecords.Count, Detail = batch[^1].Title });
            }

            var episodeIds = await db.SonarrEpisodeRecords
                .Where(e => e.Series!.SonarrInstanceId == instance.Id)
                .ToDictionaryAsync(e => e.SonarrEpisodeId, e => e.Id, ct);

            // Download IDs were not always stored, and an incremental sync never revisits old events.
            var fullHistory = forceFullSync || instance.LastSync == null
                || !await db.SonarrHistoryRecords.AnyAsync(h => h.SonarrInstanceId == instance.Id && h.DownloadId != null, ct);
            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Detail = instance.Name });
            var historyCount = 0;
            if (fullHistory)
            {
                for (int page = 1; ; page++)
                {
                    var response = await _client.GetHistoryAsync(instance.Url, instance.ApiKey, page, 1000, ct);
                    if (response?.Records is not { Count: > 0 } records) break;
                    await SaveHistoryAsync(db, instance.Id, records, episodeIds, now, ct);
                    historyCount += records.Count;
                    progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Current = historyCount, Total = response.TotalRecords, Detail = instance.Name });
                    if (historyCount >= response.TotalRecords) break;
                }
                // Every event still in Sonarr was just updated.
                // Untouched events are only written in a full sync, so their dates can't tell in a quick one.
                if (QuickSync.Current == null) await db.SonarrHistoryRecords.Where(h => h.SonarrInstanceId == instance.Id && h.LastUpdated < now).ExecuteDeleteAsync(ct);
            }
            else
            {
                var records = recent ?? await _client.GetHistorySinceAsync(instance.Url, instance.ApiKey, instance.LastSync!.Value.AddHours(-1), ct);
                await SaveHistoryAsync(db, instance.Id, records, episodeIds, now, ct);
                historyCount = records.Count;
            }

            // Written separately: the sync clears tracked entities as it goes.
            var synced = await db.SonarrInstances.FindAsync([instanceId], ct);
            if (synced != null)
            {
                synced.LastSyncAttempt = DateTime.UtcNow;
                synced.LastSyncError = null;
                synced.LastSync = now;
                await db.SaveChangesAsync(ct);
            }

            _logger.Log(QuickSync.LogLevel, "Successfully synced Sonarr instance {Name}: {SeriesCount} series, {HistoryCount} history records.",
                instance.Name, series.Count, historyCount);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during synchronization for Sonarr instance {Name}", instance.Name);
            if (!ct.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.SonarrInstances.FindAsync(instanceId);
                if (failed != null)
                {
                    failed.LastSyncAttempt = DateTime.UtcNow;
                    failed.LastSyncError = SyncFailure.Describe(ex, "Sonarr", failed.Url);
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
    }

    private static async Task SaveHistoryAsync(AppDbContext db, int instanceId, List<SonarrHistoryResource> history,
        Dictionary<int, int> recordIds, DateTime now, CancellationToken ct)
    {
        foreach (var chunk in history.Chunk(1000))
        {
            var ids = chunk.Select(h => h.Id).ToList();
            var existing = await db.SonarrHistoryRecords
                .Where(h => h.SonarrInstanceId == instanceId && ids.Contains(h.SonarrHistoryId))
                .ToDictionaryAsync(h => h.SonarrHistoryId, ct);
            foreach (var h in chunk)
            {
                if (!existing.TryGetValue(h.Id, out var record))
                {
                    record = new SonarrHistoryRecord { SonarrHistoryId = h.Id, SonarrInstanceId = instanceId };
                    existing[h.Id] = record;
                    db.SonarrHistoryRecords.Add(record);
                }
                Map(record, h, recordIds.TryGetValue(h.EpisodeId, out var id) ? id : null, now);
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private static void Map(SonarrHistoryRecord record, SonarrHistoryResource h, int? recordId, DateTime now)
    {
        record.EpisodeId = h.EpisodeId;
        record.EventType = h.EventType;
        (record.SourcePath, record.ImportedPath, record.FileId) = ArrHistory.Read(h.EventType, h.SourceTitle, h.Data);
        record.DownloadId = h.DownloadId;
        record.Date = h.Date;
        record.LastUpdated = now;
        record.SonarrEpisodeRecordId = recordId;
    }

    private static void Map(SonarrEpisodeRecord record, SonarrEpisodeResource e)
    {
        record.SeriesId = e.SeriesId;
        record.SeasonNumber = e.SeasonNumber;
        record.EpisodeNumber = e.EpisodeNumber;
        record.Title = e.Title ?? "";
        record.Monitored = e.Monitored;
        record.AirDateUtc = e.AirDateUtc;
        record.FileId = e.EpisodeFile?.Id;
        record.FilePath = e.EpisodeFile?.Path;
    }

    private string ApplyPathMapping(string path, SonarrInstance? instance)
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

    public async Task<List<SonarrInstance>> GetInstancesAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.SonarrInstances.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<SonarrSeriesRecord>> GetSeriesRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).ToListAsync(ct);
    }

    public async Task<List<SonarrEpisodeRecord>> GetEpisodeRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.SonarrEpisodeRecords.AsNoTracking().Include(e => e.Series).ThenInclude(s => s!.SonarrInstance).ToListAsync(ct);
    }

    public async Task<List<SonarrEpisodeRecord>> GetEpisodeRecordsForSeriesAsync(int instanceId, int seriesId, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var seriesRecord = await db.SonarrSeriesRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SonarrInstanceId == instanceId && s.SonarrSeriesId == seriesId, ct);

        if (seriesRecord == null) return new List<SonarrEpisodeRecord>();

        var existingEpisodes = await db.SonarrEpisodeRecords
            .AsNoTracking()
            .Include(e => e.Series)
            .Where(e => e.SonarrSeriesRecordId == seriesRecord.Id)
            .ToListAsync(ct);

        if (existingEpisodes.Any()) return existingEpisodes;

        // Fetch from API if none in DB
        var instanceRecord = await db.SonarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);
        if (instanceRecord == null) return new List<SonarrEpisodeRecord>();

        try
        {
            var episodeResources = await _client.GetEpisodesAsync(instanceRecord.Url, instanceRecord.ApiKey, seriesId, ct);
            var newEpisodes = episodeResources.Select(e =>
            {
                var record = new SonarrEpisodeRecord { SonarrEpisodeId = e.Id, SonarrSeriesRecordId = seriesRecord.Id };
                Map(record, e);
                return record;
            }).ToList();

            db.SonarrEpisodeRecords.AddRange(newEpisodes);
            await db.SaveChangesAsync(ct);

            return newEpisodes;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching episodes for series {SeriesId} in Sonarr instance {InstanceId}", seriesId, instanceId);
            return new List<SonarrEpisodeRecord>();
        }
    }

    public async Task<List<SonarrHistoryRecord>> GetHistoryRecordsForEpisodeAsync(int instanceId, int episodeId, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var instanceRecord = await db.SonarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);
        
        var query = db.SonarrEpisodeRecords
            .AsNoTracking()
            .Include(e => e.HistoryRecords)
            .Include(e => e.Series)
            .Where(e => e.SonarrEpisodeId == episodeId);

        if (instanceId > 0)
        {
            query = query.Where(e => e.Series!.SonarrInstanceId == instanceId);
        }

        var episodeRecord = await query.FirstOrDefaultAsync(ct);

        if (instanceId == 0 && episodeRecord?.Series != null)
        {
            instanceId = episodeRecord.Series.SonarrInstanceId;
        }

        instanceRecord ??= await db.SonarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);

        var records = episodeRecord?.HistoryRecords
            .OrderByDescending(h => h.Date)
            .ToList() ?? new List<SonarrHistoryRecord>();

        if (records.Any() || instanceRecord == null || episodeRecord == null)
        {
            if (instanceRecord != null)
            {
                foreach (var record in records)
                {
                    record.SourcePath = ApplyPathMapping(record.SourcePath, instanceRecord);
                }
            }
            return records;
        }

        // Fetch from API if empty
        try
        {
            // Note: Sonarr doesn't have an api/v3/history/episode endpoint.
            // We use history/series and filter by episodeId instead.
            var seriesHistory = await _client.GetSeriesHistoryAsync(instanceRecord.Url, instanceRecord.ApiKey, episodeRecord.SeriesId, ct);
            var now = DateTime.UtcNow;

            var historyIds = seriesHistory.Select(h => h.Id).ToList();
            var existingHistoryIds = await db.SonarrHistoryRecords
                .Where(h => h.SonarrInstanceId == instanceId && historyIds.Contains(h.SonarrHistoryId))
                .Select(h => h.SonarrHistoryId)
                .ToListAsync(ct);

            var newRecords = new List<SonarrHistoryRecord>();
            foreach (var h in seriesHistory)
            {
                if (existingHistoryIds.Contains(h.Id)) continue;

                var record = new SonarrHistoryRecord { SonarrHistoryId = h.Id, SonarrInstanceId = instanceId };
                Map(record, h, h.EpisodeId == episodeId ? episodeRecord.Id : null, now); // Only link to this episode if it matches

                // If it's a different episode, we should try to find its record too, 
                // but let's keep it simple and only store what we need or what we can link.
                // Actually, if we're fetching series history, we might as well save it all.
                
                db.SonarrHistoryRecords.Add(record);
                if (h.EpisodeId == episodeId)
                {
                    record.SourcePath = ApplyPathMapping(record.SourcePath, instanceRecord);
                    newRecords.Add(record);
                }
            }

            await db.SaveChangesAsync(ct);
            return newRecords.OrderByDescending(h => h.Date).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history for series {SeriesId} in Sonarr instance {InstanceId}", episodeRecord.SeriesId, instanceId);
            return new List<SonarrHistoryRecord>();
        }
    }

    public async Task AddInstanceAsync(SonarrInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.SonarrInstances.Add(instance);
        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Added Sonarr {Name}", instance.Name);
    }

    public async Task UpdateInstanceAsync(SonarrInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var stored = await db.SonarrInstances.FindAsync([instance.Id], ct);
        if (stored == null) return;
        // Another address can be another server, so read everything again. Sync results stay as they are otherwise.
        if (stored.Url != instance.Url) stored.LastSync = null;
        (stored.Name, stored.Url, stored.WebUrl, stored.ApiKey, stored.RemotePath, stored.LocalPath) =
            (instance.Name, instance.Url, instance.WebUrl, instance.ApiKey, instance.RemotePath, instance.LocalPath);
        var changed = ChangedSettings.Of(db.Entry(stored));
        await db.SaveChangesAsync(ct);
        if (changed.Length > 0) _logger.LogInformation("Changed Sonarr {Name}: {Settings}", stored.Name, changed);
    }

    public async Task DeleteInstanceAsync(int id, CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var instance = await db.SonarrInstances.FindAsync(new object[] { id }, ct);
        if (instance != null)
        {
            db.SonarrInstances.Remove(instance);
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Removed Sonarr {Name}", instance.Name);
        }
    }

    public async Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        try
        {
            var systemStatus = await _client.GetSystemStatusAsync(url, apiKey, ct);
            // Radarr and Sonarr answer the same questions, so the right key is not enough.
            return systemStatus == null || systemStatus.AppName is { Length: > 0 } name && name != "Sonarr"
                ? SyncFailure.WrongApp("Sonarr", SyncFailure.Address(url)) : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Error testing Sonarr connection for URL: {Url}", url);
            return SyncFailure.Describe(ex, "Sonarr", url);
        }
    }

    public async Task ClearAllDataAsync(CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = _dbContextFactory.CreateDbContext();
        await db.SonarrHistoryRecords.ExecuteDeleteAsync(ct);
        await db.SonarrEpisodeRecords.ExecuteDeleteAsync(ct);
        await db.SonarrSeriesRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("Successfully cleared all Sonarr series, episodes, and history from the database.");
    }

    public async Task<SonarrLookupResult> GetEpisodeFileLookupAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var instances = await db.SonarrInstances.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        var allSeries = await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).ToListAsync(ct);
        var history = (await db.SonarrHistoryRecords.AsNoTracking()
            .Where(h => h.SonarrEpisodeRecordId != null && (h.EventType == ArrHistory.Imported || h.EventType == ArrHistory.EpisodeRenamed))
            .ToListAsync(ct))
            .ToLookup(h => h.SonarrEpisodeRecordId!.Value);
        var episodes = await db.SonarrEpisodeRecords.AsNoTracking()
            .OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber)
            .ToListAsync(ct);
        var seriesById = allSeries.ToDictionary(s => s.Id);

        var result = new SonarrLookupResult { AllSeries = allSeries, AllEpisodes = episodes };
        foreach (var episode in episodes)
        {
            var series = seriesById.GetValueOrDefault(episode.SonarrSeriesRecordId);
            episode.Series = series;

            var (fileName, downloadId, record) = ArrHistory.Resolve(history[episode.Id], episode.FileId, episode.FilePath, result.SourceToImportedMap);
            if (fileName == null) continue;

            if (record != null)
            {
                instances.TryGetValue(record.SonarrInstanceId, out var instance);
                record.SourcePath = ApplyPathMapping(record.SourcePath, instance);
                record.EpisodeRecord = episode;
                record.SonarrInstance = series?.SonarrInstance;
            }

            if (!result.EpisodeByImportedFile.TryGetValue(fileName, out var entries))
                result.EpisodeByImportedFile[fileName] = entries = [];
            entries.Add((series, episode, record));

            if (downloadId == null) continue;
            if (!result.DownloadIdToImportedFiles.TryGetValue(downloadId, out var files))
                result.DownloadIdToImportedFiles[downloadId] = files = [];
            if (!files.Contains(fileName, StringComparer.OrdinalIgnoreCase)) files.Add(fileName);
        }
        return result;
    }
}
