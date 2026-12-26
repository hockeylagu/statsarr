using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Clients;
using Statsarr.Models;

namespace Statsarr.Services;

public class SonarrService : ISonarrService
{
    private readonly ISonarrClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<SonarrService> _logger;

    public SonarrService(
        ISonarrClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<SonarrService> logger)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    public async Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting synchronization for all Sonarr instances...");
        var instances = await GetInstancesAsync(ct);
        progress?.Report(new SyncProgress { Operation = "Syncing all Sonarr instances...", Total = instances.Count });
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
        var instance = await db.SonarrInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("Sonarr instance with ID {InstanceId} not found.", instanceId);
            return;
        }

        try
        {
            _logger.LogInformation("Starting synchronization for Sonarr instance: {Name} ({Url})", instance.Name, instance.Url);
            var now = DateTime.UtcNow;

            if (forceFullSync || instance.LastSync == null)
            {
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching series...", Detail = instance.Name });

                var series = await _client.GetSeriesAsync(instance.Url, instance.ApiKey, ct);

                // Upsert Series
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing series...", Total = series.Count, Detail = instance.Name });
                var existingSeries = await db.SonarrSeriesRecords
                    .Where(s => s.SonarrInstanceId == instance.Id)
                    .ToDictionaryAsync(s => s.SonarrSeriesId, ct);

                var seriesRecords = new List<SonarrSeriesRecord>();
                foreach (var s in series)
                {
                    if (existingSeries.TryGetValue(s.Id, out var existing))
                    {
                        existing.Title = s.Title;
                        existing.Year = s.Year;
                        existing.Path = s.Path;
                        existing.TvdbId = s.TvdbId;
                        existing.TagIds = s.Tags == null ? existing.TagIds : string.Join(",", s.Tags);
                        existing.Monitored = s.Monitored;
                        existing.LastUpdated = now;
                        seriesRecords.Add(existing);
                        existingSeries.Remove(s.Id);
                    }
                    else
                    {
                        var @new = new SonarrSeriesRecord
                        {
                            SonarrSeriesId = s.Id,
                            Title = s.Title,
                            Year = s.Year,
                            Path = s.Path,
                            TvdbId = s.TvdbId,
                            TagIds = s.Tags == null ? null : string.Join(",", s.Tags),
                            Monitored = s.Monitored,
                            SonarrInstanceId = instance.Id,
                            LastUpdated = now
                        };
                        db.SonarrSeriesRecords.Add(@new);
                        seriesRecords.Add(@new);
                    }
                }

                // Remove series no longer in Sonarr
                if (existingSeries.Any())
                {
                    db.SonarrSeriesRecords.RemoveRange(existingSeries.Values);
                }

                await db.SaveChangesAsync(ct);

                // Fetch and Upsert Episodes per Series (keeping per-series as there's no efficient global episodes API)
                var episodeRecords = new List<SonarrEpisodeRecord>();
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing episodes...", Total = seriesRecords.Count, Detail = instance.Name });
                for (int i = 0; i < seriesRecords.Count; i++)
                {
                    var sRecord = seriesRecords[i];
                    progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing episodes...", Current = i + 1, Total = seriesRecords.Count, Detail = sRecord.Title });
                    var episodeResources = await _client.GetEpisodesAsync(instance.Url, instance.ApiKey, sRecord.SonarrSeriesId, ct);
                    var existingEpisodes = await db.SonarrEpisodeRecords
                        .Where(e => e.SonarrSeriesRecordId == sRecord.Id)
                        .ToDictionaryAsync(e => e.SonarrEpisodeId, ct);

                    foreach (var er in episodeResources)
                    {
                        if (existingEpisodes.TryGetValue(er.Id, out var existingE))
                        {
                            existingE.Title = er.Title;
                            existingE.SeasonNumber = er.SeasonNumber;
                            existingE.EpisodeNumber = er.EpisodeNumber;
                            existingE.Monitored = er.Monitored;
                            existingE.LastUpdated = now;
                            episodeRecords.Add(existingE);
                            existingEpisodes.Remove(er.Id);
                        }
                        else
                        {
                            var newE = new SonarrEpisodeRecord
                            {
                                SonarrEpisodeId = er.Id,
                                SeriesId = er.SeriesId,
                                SeasonNumber = er.SeasonNumber,
                                EpisodeNumber = er.EpisodeNumber,
                                Title = er.Title,
                                Monitored = er.Monitored,
                                SonarrSeriesRecordId = sRecord.Id,
                                LastUpdated = now
                            };
                            db.SonarrEpisodeRecords.Add(newE);
                            episodeRecords.Add(newE);
                        }
                    }
                    if (existingEpisodes.Any())
                    {
                        var epIds = existingEpisodes.Values.Select(e => e.Id).ToList();
                        await db.SonarrHistoryRecords
                            .Where(h => h.SonarrEpisodeRecordId != null && epIds.Contains(h.SonarrEpisodeRecordId.Value))
                            .ExecuteDeleteAsync(ct);
                        db.SonarrEpisodeRecords.RemoveRange(existingEpisodes.Values);
                    }
                    await db.SaveChangesAsync(ct);
                }

                // Fetch and Upsert History (Global Paginated)
                var episodeLookup = await db.SonarrEpisodeRecords
                    .Include(e => e.Series)
                    .Where(e => e.Series != null && e.Series.SonarrInstanceId == instance.Id)
                    .ToDictionaryAsync(e => e.SonarrEpisodeId, ct);

                int historyPage = 1;
                int historyPageSize = 1000;
                bool historyHasMore = true;

                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Detail = "Fetching pages..." });
                while (historyHasMore)
                {
                    progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing history...", Detail = $"Page {historyPage}" });
                    var historyResponse = await _client.GetHistoryAsync(instance.Url, instance.ApiKey, historyPage, historyPageSize, ct);
                    if (historyResponse?.Records == null || !historyResponse.Records.Any())
                    {
                        break;
                    }

                    var historyIds = historyResponse.Records.Select(h => h.Id).ToList();
                    var existingHistory = await db.SonarrHistoryRecords
                        .Where(h => h.SonarrInstanceId == instance.Id && historyIds.Contains(h.SonarrHistoryId))
                        .ToDictionaryAsync(h => h.SonarrHistoryId, ct);

                    foreach (var h in historyResponse.Records)
                    {
                        string sourcePath = string.Empty;
                        string importedPath = string.Empty;

                        if (h.EventType == "episodeFileRenamed")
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

                        episodeLookup.TryGetValue(h.EpisodeId, out var epRecord);

                        if (existingHistory.TryGetValue(h.Id, out var existing))
                        {
                            existing.EpisodeId = h.EpisodeId;
                            existing.EventType = h.EventType;
                            existing.SourcePath = sourcePath;
                            existing.ImportedPath = importedPath;
                            existing.DownloadId = h.DownloadId;
                            existing.Date = h.Date;
                            existing.LastUpdated = now;
                            existing.SonarrEpisodeRecordId = epRecord?.Id;
                            existingHistory.Remove(h.Id);
                        }
                        else
                        {
                            db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
                            {
                                SonarrHistoryId = h.Id,
                                EpisodeId = h.EpisodeId,
                                EventType = h.EventType,
                                SourcePath = sourcePath,
                                ImportedPath = importedPath,
                                DownloadId = h.DownloadId,
                                Date = h.Date,
                                SonarrInstanceId = instance.Id,
                                LastUpdated = now,
                                SonarrEpisodeRecordId = epRecord?.Id
                            });
                        }
                    }

                    await db.SaveChangesAsync(ct);
                    historyPage++;
                    historyHasMore = historyResponse.Records.Count == historyPageSize;
                }
            }
            else
            {
                // Delta Sync: refresh single-call series catalog so Monitored, TagIds, and deletions stay accurate,
                // then use GET /api/v3/history/since to incrementally refresh history and affected series' episodes.
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing series catalog...", Detail = instance.Name });
                var catalogSeries = await _client.GetSeriesAsync(instance.Url, instance.ApiKey, ct);
                bool catalogSynced = catalogSeries != null && catalogSeries.Count > 0;
                var newlyAddedSeriesIds = new HashSet<int>();
                if (catalogSynced)
                {
                    var existingSeries = await db.SonarrSeriesRecords
                        .Where(s => s.SonarrInstanceId == instance.Id)
                        .ToDictionaryAsync(s => s.SonarrSeriesId, ct);

                    foreach (var s in catalogSeries!)
                    {
                        if (existingSeries.TryGetValue(s.Id, out var existing))
                        {
                            existing.Title = s.Title;
                            existing.Year = s.Year;
                            existing.Path = s.Path;
                            existing.TvdbId = s.TvdbId;
                            existing.TagIds = s.Tags == null ? existing.TagIds : string.Join(",", s.Tags);
                            existing.Monitored = s.Monitored;
                            existing.LastUpdated = now;
                            existingSeries.Remove(s.Id);
                        }
                        else
                        {
                            db.SonarrSeriesRecords.Add(new SonarrSeriesRecord
                            {
                                SonarrSeriesId = s.Id,
                                Title = s.Title,
                                Year = s.Year,
                                Path = s.Path,
                                TvdbId = s.TvdbId,
                                TagIds = s.Tags == null ? null : string.Join(",", s.Tags),
                                Monitored = s.Monitored,
                                SonarrInstanceId = instance.Id,
                                LastUpdated = now
                            });
                            newlyAddedSeriesIds.Add(s.Id);
                        }
                    }

                    if (existingSeries.Any())
                    {
                        db.SonarrSeriesRecords.RemoveRange(existingSeries.Values);
                    }

                    await db.SaveChangesAsync(ct);
                }

                var thresholdDate = instance.LastSync?.AddHours(-1) ?? DateTime.MinValue;
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing new history...", Detail = "Polling new events..." });
                
                var newHistory = await _client.GetHistorySinceAsync(instance.Url, instance.ApiKey, thresholdDate, ct);
                var seriesToRefreshEpisodes = newHistory.Select(h => h.SeriesId).Concat(newlyAddedSeriesIds).Distinct().ToList();
                if (seriesToRefreshEpisodes.Any())
                {
                    progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching referenced series...", Total = seriesToRefreshEpisodes.Count, Detail = instance.Name });
                    
                    int currentIdx = 0;
                    foreach (var sId in seriesToRefreshEpisodes)
                    {
                        currentIdx++;
                        progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching series details...", Current = currentIdx, Total = seriesToRefreshEpisodes.Count, Detail = $"Series ID {sId}" });

                        var seriesRecord = await db.SonarrSeriesRecords
                            .FirstOrDefaultAsync(x => x.SonarrInstanceId == instance.Id && x.SonarrSeriesId == sId, ct);

                        if (!catalogSynced || seriesRecord == null)
                        {
                            var s = await _client.GetSeriesByIdAsync(instance.Url, instance.ApiKey, sId, ct);
                            if (s == null) continue;

                            if (seriesRecord != null)
                            {
                                seriesRecord.Title = s.Title;
                                seriesRecord.Year = s.Year;
                                seriesRecord.Path = s.Path;
                                seriesRecord.TvdbId = s.TvdbId;
                                seriesRecord.TagIds = s.Tags == null ? seriesRecord.TagIds : string.Join(",", s.Tags);
                                seriesRecord.Monitored = s.Monitored;
                                seriesRecord.LastUpdated = now;
                            }
                            else
                            {
                                seriesRecord = new SonarrSeriesRecord
                                {
                                    SonarrSeriesId = s.Id,
                                    Title = s.Title,
                                    Year = s.Year,
                                    Path = s.Path,
                                    TvdbId = s.TvdbId,
                                    TagIds = s.Tags == null ? null : string.Join(",", s.Tags),
                                    Monitored = s.Monitored,
                                    SonarrInstanceId = instance.Id,
                                    LastUpdated = now
                                };
                                db.SonarrSeriesRecords.Add(seriesRecord);
                            }

                            // We must save series to obtain its PK in case it's a new series before syncing episodes
                            await db.SaveChangesAsync(ct);
                        }

                        var episodeResources = await _client.GetEpisodesAsync(instance.Url, instance.ApiKey, sId, ct);
                        var existingEpisodes = await db.SonarrEpisodeRecords
                            .Where(e => e.SonarrSeriesRecordId == seriesRecord.Id)
                            .ToDictionaryAsync(e => e.SonarrEpisodeId, ct);

                        foreach (var er in episodeResources)
                        {
                            if (existingEpisodes.TryGetValue(er.Id, out var existingE))
                            {
                                existingE.Title = er.Title;
                                existingE.SeasonNumber = er.SeasonNumber;
                                existingE.EpisodeNumber = er.EpisodeNumber;
                                existingE.Monitored = er.Monitored;
                                existingE.LastUpdated = now;
                                existingEpisodes.Remove(er.Id);
                            }
                            else
                            {
                                var newE = new SonarrEpisodeRecord
                                {
                                    SonarrEpisodeId = er.Id,
                                    SeriesId = er.SeriesId,
                                    SeasonNumber = er.SeasonNumber,
                                    EpisodeNumber = er.EpisodeNumber,
                                    Title = er.Title,
                                    Monitored = er.Monitored,
                                    SonarrSeriesRecordId = seriesRecord.Id,
                                    LastUpdated = now
                                };
                                db.SonarrEpisodeRecords.Add(newE);
                            }
                        }

                        if (existingEpisodes.Any())
                        {
                            var epIds = existingEpisodes.Values.Select(e => e.Id).ToList();
                            await db.SonarrHistoryRecords
                                .Where(h => h.SonarrEpisodeRecordId != null && epIds.Contains(h.SonarrEpisodeRecordId.Value))
                                .ExecuteDeleteAsync(ct);
                            db.SonarrEpisodeRecords.RemoveRange(existingEpisodes.Values);
                        }

                        await db.SaveChangesAsync(ct);
                    }

                    // Pre-fetch all episode records for this instance so we can quickly link them
                    var episodeLookup = await db.SonarrEpisodeRecords
                        .Include(e => e.Series)
                        .Where(e => e.Series != null && e.Series.SonarrInstanceId == instance.Id)
                        .ToDictionaryAsync(e => e.SonarrEpisodeId, ct);

                    // Insert or update history records
                    var historyIds = newHistory.Select(h => h.Id).ToList();
                    var existingHistory = await db.SonarrHistoryRecords
                        .Where(h => h.SonarrInstanceId == instance.Id && historyIds.Contains(h.SonarrHistoryId))
                        .ToDictionaryAsync(h => h.SonarrHistoryId, ct);

                    foreach (var h in newHistory)
                    {
                        string sourcePath = string.Empty;
                        string importedPath = string.Empty;

                        if (h.EventType == "episodeFileRenamed")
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

                        episodeLookup.TryGetValue(h.EpisodeId, out var epRecord);

                        if (existingHistory.TryGetValue(h.Id, out var existing))
                        {
                            existing.EpisodeId = h.EpisodeId;
                            existing.EventType = h.EventType;
                            existing.SourcePath = sourcePath;
                            existing.ImportedPath = importedPath;
                            existing.DownloadId = h.DownloadId;
                            existing.Date = h.Date;
                            existing.LastUpdated = now;
                            existing.SonarrEpisodeRecordId = epRecord?.Id;
                        }
                        else
                        {
                            db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
                            {
                                SonarrHistoryId = h.Id,
                                EpisodeId = h.EpisodeId,
                                EventType = h.EventType,
                                SourcePath = sourcePath,
                                ImportedPath = importedPath,
                                DownloadId = h.DownloadId,
                                Date = h.Date,
                                SonarrInstanceId = instance.Id,
                                LastUpdated = now,
                                SonarrEpisodeRecordId = epRecord?.Id
                            });
                        }
                    }

                    await db.SaveChangesAsync(ct);
                }
            }

            instance.LastSyncAttempt = DateTime.UtcNow;
            instance.LastSyncError = null;
            instance.LastSync = now;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation("Successfully synced Sonarr instance {Name}.", instance.Name);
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
                    failed.LastSyncError = ex.GetType().Name;
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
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
            var now = DateTime.UtcNow;

            var newEpisodes = episodeResources.Select(e => new SonarrEpisodeRecord
            {
                SonarrEpisodeId = e.Id,
                SeriesId = e.SeriesId,
                SeasonNumber = e.SeasonNumber,
                EpisodeNumber = e.EpisodeNumber,
                Title = e.Title,
                Monitored = e.Monitored,
                SonarrSeriesRecordId = seriesRecord.Id,
                LastUpdated = now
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

                string sourcePath = string.Empty;
                string importedPath = string.Empty;

                if (h.EventType == "episodeFileRenamed")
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

                var record = new SonarrHistoryRecord
                {
                    SonarrHistoryId = h.Id,
                    EpisodeId = h.EpisodeId,
                    EventType = h.EventType,
                    SourcePath = sourcePath,
                    ImportedPath = importedPath,
                    DownloadId = h.DownloadId,
                    Date = h.Date,
                    SonarrInstanceId = instanceId,
                    LastUpdated = now,
                    SonarrEpisodeRecordId = h.EpisodeId == episodeId ? episodeRecord.Id : null // Only link to this episode if it matches
                };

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
    }

    public async Task UpdateInstanceAsync(SonarrInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.SonarrInstances.Update(instance);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteInstanceAsync(int id, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var instance = await db.SonarrInstances.FindAsync(new object[] { id }, ct);
        if (instance != null)
        {
            db.SonarrInstances.Remove(instance);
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
            _logger.LogError(ex, "Error testing Sonarr connection for URL: {Url}", url);
            return false;
        }
    }

    public async Task ClearAllDataAsync(CancellationToken ct = default)
    {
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
        var history = await db.SonarrHistoryRecords.AsNoTracking()
            .Include(h => h.EpisodeRecord)
                .ThenInclude(e => e!.Series)
            .Include(h => h.SonarrInstance)
            .Where(h => h.SonarrEpisodeRecordId != null && (h.EventType == "downloadFolderImported" || h.EventType == "episodeFileRenamed"))
            .OrderByDescending(h => h.Date)
            .ToListAsync(ct);

        var result = new SonarrLookupResult
        {
            AllSeries = allSeries
        };

        // We process history in chronological order to build the path bridges
        // but for the final lookup, we want the "latest" imported file.
        // Actually, let's group by episode to find the final state.
        
        var historyByEpisode = history
            .GroupBy(h => (h.SonarrInstanceId, h.EpisodeId))
            .ToDictionary(g => g.Key, g => g.OrderBy(h => h.Date).ToList());

        foreach (var episodeGroup in historyByEpisode.Values)
        {
            var instanceId = episodeGroup.First().SonarrInstanceId;
            instances.TryGetValue(instanceId, out var instance);
            
            string? currentOriginalFileName = null;
            string? currentImportedFileName = null;
            string? currentDownloadId = null;
            SonarrHistoryRecord? lastImportRecord = null;

            foreach (var h in episodeGroup)
            {
                var sourceFileName = Path.GetFileName(h.SourcePath);
                var importedFileName = Path.GetFileName(h.ImportedPath);

                if (h.EventType == "downloadFolderImported")
                {
                    currentOriginalFileName = sourceFileName;
                    currentImportedFileName = importedFileName;
                    if (!string.IsNullOrWhiteSpace(h.DownloadId))
                        currentDownloadId = h.DownloadId;
                    lastImportRecord = h;
                }
                else if (h.EventType == "episodeFileRenamed")
                {
                    // If we have a rename, the "source" of this rename should match our current imported name
                    // and the "imported" of this rename is the new name.
                    currentImportedFileName = importedFileName;
                    // We don't update lastImportRecord as we still want to link to the original download if possible
                    // or maybe we should? The UI might want the latest history event.
                    lastImportRecord = h; 
                }

                // Update bridge: map original to latest imported
                if (!string.IsNullOrEmpty(currentOriginalFileName) && !string.IsNullOrEmpty(currentImportedFileName))
                {
                    if (!currentOriginalFileName.Equals(currentImportedFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        result.SourceToImportedMap[currentOriginalFileName] = currentImportedFileName;
                    }
                    else
                    {
                        result.SourceToImportedMap.Remove(currentOriginalFileName);
                    }
                }
                
                // If it was renamed from a previously imported name, bridge that too
                if (!string.IsNullOrEmpty(sourceFileName) && !string.IsNullOrEmpty(currentImportedFileName))
                {
                    if (!sourceFileName.Equals(currentImportedFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        result.SourceToImportedMap[sourceFileName] = currentImportedFileName;
                    }
                    else
                    {
                        result.SourceToImportedMap.Remove(sourceFileName);
                    }
                }
            }

            if (!string.IsNullOrEmpty(currentImportedFileName) && lastImportRecord != null)
            {
                var episode = lastImportRecord.EpisodeRecord;
                var series = episode?.Series;

                lastImportRecord.SourcePath = ApplyPathMapping(lastImportRecord.SourcePath, instance);
                
                if (!result.EpisodeByImportedFile.TryGetValue(currentImportedFileName, out var episodes))
                {
                    episodes = new List<(SonarrSeriesRecord? Series, SonarrEpisodeRecord? Episode, SonarrHistoryRecord? History)>();
                    if (series != null) series.SonarrInstance = lastImportRecord.SonarrInstance;
                    result.EpisodeByImportedFile[currentImportedFileName] = episodes;
                }

                if (!episodes.Any(e => e.Episode?.Id == episode?.Id))
                {
                    episodes.Add((series, episode, lastImportRecord));
                }

                if (!string.IsNullOrWhiteSpace(currentDownloadId))
                {
                    if (!result.DownloadIdToImportedFiles.TryGetValue(currentDownloadId, out var files))
                    {
                        files = new List<string>();
                        result.DownloadIdToImportedFiles[currentDownloadId] = files;
                    }
                    if (!files.Contains(currentImportedFileName, StringComparer.OrdinalIgnoreCase))
                    {
                        files.Add(currentImportedFileName);
                    }
                }
            }
        }

        return result;
    }
}
