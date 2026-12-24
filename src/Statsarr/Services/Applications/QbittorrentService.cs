using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Clients;
using Statsarr.Models;

namespace Statsarr.Services;

public class QbittorrentService : IQbittorrentService
{
    private readonly IQbittorrentClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<QbittorrentService> _logger;

    public QbittorrentService(
        IQbittorrentClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<QbittorrentService> logger)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    public async Task AddInstanceAsync(Statsarr.Data.QbittorrentInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.QbittorrentInstances.Add(instance);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateInstanceAsync(Statsarr.Data.QbittorrentInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.QbittorrentInstances.Update(instance);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteInstanceAsync(int id, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var instance = await db.QbittorrentInstances.FindAsync(new object[] { id }, ct);
        if (instance != null)
        {
            db.QbittorrentInstances.Remove(instance);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<bool> TestConnectionAsync(string url, string username, string password, CancellationToken ct = default)
    {
        try
        {
            var cookie = await _client.LoginAsync(url, username, password, ct);
            return !string.IsNullOrEmpty(cookie);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing qBittorrent connection for URL: {Url}", url);
            return false;
        }
    }

    public async Task ClearAllDataAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        await db.TorrentFileRecords.ExecuteDeleteAsync(ct);
        await db.TorrentRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("Successfully cleared all qBittorrent torrents and files from the database.");
    }

    public async Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        var instances = await GetInstancesAsync(ct);
        progress?.Report(new SyncProgress { Operation = "Syncing all qBittorrent instances...", Total = instances.Count });

        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            progress?.Report(new SyncProgress { Operation = $"Syncing {instance.Name}...", Current = i + 1, Total = instances.Count, Detail = instance.Name });
            await SyncInstanceTorrentsAsync(instance.Id, forceFullSync, progress, ct);
        }
    }

    public async Task SyncInstanceTorrentsAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting synchronization for qBittorrent instance ID: {InstanceId}", instanceId);

        using var db = _dbContextFactory.CreateDbContext();
        var instance = await db.QbittorrentInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("qBit instance with ID {InstanceId} not found in database.", instanceId);
            return;
        }

        try
        {
            var cookie = await _client.LoginAsync(instance.Url, instance.Username, instance.Password, ct);
            if (string.IsNullOrEmpty(cookie))
            {
                _logger.LogWarning("Failed to login to qBit instance {Name} ({Url})", instance.Name, instance.Url);
                throw new InvalidOperationException("Torrent login failed.");
            }

            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching torrents...", Detail = instance.Name });
            var torrentItems = await _client.GetTorrentsAsync(instance.Url, cookie, ct);

            var now = DateTime.UtcNow;

            // 1. Get existing torrents for this instance
            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing torrents...", Total = torrentItems.Count, Detail = instance.Name });
            var existingTorrents = await db.TorrentRecords
                .Where(t => t.QbittorrentInstanceId == instance.Id)
                .ToDictionaryAsync(t => t.Hash, ct);

            var seenHashes = new HashSet<string>();
            var activeTorrentRecords = new List<TorrentRecord>();

            // 2. Upsert Torrents
            int updatedCount = 0;
            for (int i = 0; i < torrentItems.Count; i++)
            {
                var t = torrentItems[i];
                seenHashes.Add(t.Hash);
                if (existingTorrents.TryGetValue(t.Hash, out var existing))
                {
                    bool skipUpdate = false;
                    if (instance.LastSync.HasValue)
                    {
                        var lastSyncUtc = DateTime.SpecifyKind(instance.LastSync.Value, DateTimeKind.Utc);
                        var lastSyncUnix = new DateTimeOffset(lastSyncUtc).ToUnixTimeSeconds();

                        // Optimization: If the torrent was added before our last sync and is already finished,
                        // we can skip updating it entirely as its core matching metadata remains unchanged.
                        // Since LastUpdated is not a necessity to refresh, this avoids DB updates and EF change tracking overhead.
                        if (t.AddedOn < lastSyncUnix && existing.IsFinished)
                        {
                            skipUpdate = true;
                        }
                    }

                    if (!skipUpdate)
                    {
                        updatedCount++;
                        progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing torrents...", Current = updatedCount, Total = torrentItems.Count, Detail = t.Name });

                        existing.Name = t.Name;
                        existing.SavePath = t.SavePath;
                        existing.State = t.State;
                        existing.Size = t.Size;
                        existing.Ratio = t.Ratio;
                        existing.Downloaded = t.Downloaded;
                        existing.Uploaded = t.Uploaded;
                        existing.AddedOn = t.AddedOn;
                        existing.CompletionOn = t.CompletionOn;
                        existing.Category = t.Category;
                        existing.Tags = t.Tags;
                        existing.ContentPath = t.ContentPath;
                        existing.LastUpdated = now;
                    }
                    activeTorrentRecords.Add(existing);
                }
                else
                {
                    updatedCount++;
                    progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing torrents...", Current = updatedCount, Total = torrentItems.Count, Detail = t.Name });

                    var newTorrent = new TorrentRecord
                    {
                        Hash = t.Hash,
                        Name = t.Name,
                        SavePath = t.SavePath,
                        State = t.State,
                        Size = t.Size,
                        Ratio = t.Ratio,
                        Downloaded = t.Downloaded,
                        Uploaded = t.Uploaded,
                        AddedOn = t.AddedOn,
                        CompletionOn = t.CompletionOn,
                        Category = t.Category,
                        Tags = t.Tags,
                        ContentPath = t.ContentPath,
                        QbittorrentInstanceId = instance.Id,
                        LastUpdated = now
                    };
                    db.TorrentRecords.Add(newTorrent);
                    activeTorrentRecords.Add(newTorrent);
                }
            }

            // 3. Remove stale torrents
            var torrentsToRemove = existingTorrents.Values.Where(t => !seenHashes.Contains(t.Hash)).ToList();
            if (torrentsToRemove.Any())
            {
                db.TorrentRecords.RemoveRange(torrentsToRemove);
            }

            // Save to ensure we have IDs for new torrents
            await db.SaveChangesAsync(ct);

            // 4. Sync Files for each active torrent
            var activeIds = activeTorrentRecords.Select(t => t.Id).ToList();

            // Chunk activeIds for SQLite parameter limits if necessary, though typical limits are 1000. We will assume <1000 or EF core handles parameterized lists securely via temp tables or batching.
            // To be safe, we will fetch grouped by instance id.
            var torrentIdsWithFiles = await db.TorrentFileRecords
                .Where(f => f.TorrentRecord.QbittorrentInstanceId == instance.Id)
                .Select(f => f.TorrentRecordId)
                .Distinct()
                .ToHashSetAsync(ct);

            var torrentsToFetchFiles = new List<TorrentRecord>();
            foreach (var torrentRecord in activeTorrentRecords)
            {
                bool hasFiles = torrentIdsWithFiles.Contains(torrentRecord.Id);

                // We ONLY fetch API files for torrents that are FINISHED downloading AND (do not already have files synced OR it's a full sync).
                if (torrentRecord.IsFinished && (forceFullSync || !hasFiles))
                {
                    torrentsToFetchFiles.Add(torrentRecord);
                }
            }

            if (torrentsToFetchFiles.Any())
            {
                if (forceFullSync)
                {
                    // Clear existing files for the torrents we are about to re-fetch
                    var idsToClear = torrentsToFetchFiles.Select(t => t.Id).ToList();
                    await db.TorrentFileRecords
                        .Where(f => idsToClear.Contains(f.TorrentRecordId))
                        .ExecuteDeleteAsync(ct);
                }

                _logger.LogInformation("Syncing files for {Count} torrents (ForceFullSync: {Force}).", torrentsToFetchFiles.Count, forceFullSync);
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching files for new torrents...", Total = torrentsToFetchFiles.Count, Detail = instance.Name });

                var semaphore = new SemaphoreSlim(10);
                var newFileRecords = new System.Collections.Concurrent.ConcurrentBag<TorrentFileRecord>();

                int filesFetched = 0;
                var fetchTasks = torrentsToFetchFiles.Select(async torrentRecord =>
                {
                    await semaphore.WaitAsync(ct);
                    try
                    {
                        var files = await _client.GetTorrentFilesAsync(instance.Url, cookie, torrentRecord.Hash, ct);
                        foreach (var f in files)
                        {
                            newFileRecords.Add(new TorrentFileRecord
                            {
                                TorrentHash = torrentRecord.Hash,
                                Name = f.Name,
                                Size = f.Size,
                                LastUpdated = now,
                                TorrentRecordId = torrentRecord.Id
                            });
                        }
                        Interlocked.Increment(ref filesFetched);
                        progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching files for new torrents...", Current = filesFetched, Total = torrentsToFetchFiles.Count, Detail = torrentRecord.Name });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to fetch files for finished torrent {Hash} from {Url}", torrentRecord.Hash, instance.Url);
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                });

                await Task.WhenAll(fetchTasks);

                if (!newFileRecords.IsEmpty)
                {
                    db.TorrentFileRecords.AddRange(newFileRecords);
                }
            }

            instance.LastSyncAttempt = DateTime.UtcNow;
            instance.LastSyncError = null;
            instance.LastSync = now;
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Successfully synced qBittorrent instance {Name}: {Count} torrents.", instance.Name, activeTorrentRecords.Count);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during synchronization for qBittorrent instance {Name}", instance.Name);
            if (!ct.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.QbittorrentInstances.FindAsync(instanceId);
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

    public async Task<List<QbittorrentInstance>> GetInstancesAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.QbittorrentInstances.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<TorrentRecord>> GetTorrentsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.TorrentRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<QbitFile>> GetTorrentFilesAsync(int instanceId, string hash, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();

        // Check DB cache first
        var cached = await db.TorrentFileRecords
            .AsNoTracking()
            .Where(f => f.TorrentHash == hash)
            .ToListAsync(ct);

        if (cached.Any())
        {
            return cached.Select(f => new QbitFile { Name = f.Name, Size = f.Size }).ToList();
        }

        // Fall back to API if not cached
        _logger.LogInformation("No cached files for hash {Hash}, fetching from API.", hash);
        var instance = await db.QbittorrentInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("qBit instance with ID {InstanceId} not found in database.", instanceId);
            return new List<QbitFile>();
        }

        var cookie = await _client.LoginAsync(instance.Url, instance.Username, instance.Password, ct);
        if (string.IsNullOrEmpty(cookie))
        {
            _logger.LogWarning("Failed to login to qBit instance {Name} ({Url})", instance.Name, instance.Url);
            return new List<QbitFile>();
        }

        var files = await _client.GetTorrentFilesAsync(instance.Url, cookie, hash, ct);

        if (files.Any())
        {
            var torrentRecord = await db.TorrentRecords.FirstOrDefaultAsync(t => t.Hash == hash && t.QbittorrentInstanceId == instanceId, ct);
            if (torrentRecord != null)
            {
                var now = DateTime.UtcNow;
                var records = files.Select(f => new TorrentFileRecord
                {
                    TorrentHash = hash,
                    Name = f.Name,
                    Size = f.Size,
                    LastUpdated = now,
                    TorrentRecordId = torrentRecord.Id
                });
                db.TorrentFileRecords.AddRange(records);
                await db.SaveChangesAsync(ct);
                _logger.LogInformation("Cached {Count} files for torrent {Hash} in DB.", files.Count, hash);
            }
        }

        return files;
    }

    public async Task<List<TorrentFileRecord>> GetTorrentFileRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.TorrentFileRecords.AsNoTracking().ToListAsync(ct);
    }
}
