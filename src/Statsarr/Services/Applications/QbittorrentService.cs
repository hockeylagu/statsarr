using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Clients;
using Statsarr.Models;

namespace Statsarr.Services;

public class QbittorrentService : IQbittorrentService
{
    private readonly IQbittorrentClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<QbittorrentService> _logger;
    private readonly IMatchStore? _matchStore;

    public QbittorrentService(
        IQbittorrentClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<QbittorrentService> logger, IMatchStore? matchStore = null)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public async Task AddInstanceAsync(Statsarr.Data.QbittorrentInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.QbittorrentInstances.Add(instance);
        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Added qBittorrent {Name}", instance.Name);
    }

    public async Task UpdateInstanceAsync(Statsarr.Data.QbittorrentInstance instance, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var stored = await db.QbittorrentInstances.FindAsync([instance.Id], ct);
        if (stored == null) return;
        // Another address can be another server. Sync results stay as they are otherwise.
        if (stored.Url != instance.Url) stored.LastSync = null;
        (stored.Name, stored.Url, stored.WebUrl, stored.Username, stored.Password) =
            (instance.Name, instance.Url, instance.WebUrl, instance.Username, instance.Password);
        var changed = ChangedSettings.Of(db.Entry(stored));
        await db.SaveChangesAsync(ct);
        if (changed.Length > 0) _logger.LogInformation("Changed qBittorrent {Name}: {Settings}", stored.Name, changed);
    }

    public async Task DeleteInstanceAsync(int id, CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var instance = await db.QbittorrentInstances.FindAsync(new object[] { id }, ct);
        if (instance != null)
        {
            // The torrents have no link to the instance that would delete them with it. Their files follow them.
            db.TorrentRecords.RemoveRange(await db.TorrentRecords.Where(t => t.QbittorrentInstanceId == id).ToListAsync(ct));
            db.QbittorrentInstances.Remove(instance);
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Removed qBittorrent {Name}", instance.Name);
        }
    }

    public async Task<string?> TestConnectionAsync(string url, string username, string password, CancellationToken ct = default)
    {
        try
        {
            await _client.LoginAsync(url, username, password, ct);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Error testing qBittorrent connection for URL: {Url}", url);
            return SyncFailure.Describe(ex, "qBittorrent", url);
        }
    }

    public async Task ClearAllDataAsync(CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = _dbContextFactory.CreateDbContext();
        await db.TorrentFileRecords.ExecuteDeleteAsync(ct);
        await db.TorrentRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("Successfully cleared all qBittorrent torrents and files from the database.");
    }

    public async Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        var instances = await GetInstancesAsync(ct);
        progress?.Report(new SyncProgress { Operation = "Syncing all qBittorrent instances...", Total = instances.Count });
        var failures = new List<Exception>();
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            progress?.Report(new SyncProgress { Operation = $"Syncing {instance.Name}...", Current = i + 1, Total = instances.Count, Detail = instance.Name });
            try
            {
                await SyncInstanceTorrentsAsync(instance.Id, forceFullSync, progress, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One unreachable instance must not keep the others out of date.
                failures.Add(new InvalidOperationException($"{instance.Name}: {SyncFailure.Describe(ex, "qBittorrent", instance.Url)}", ex));
            }
        }
        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(" ", failures.Select(f => f.Message)), new AggregateException(failures));
    }

    public async Task SyncInstanceTorrentsAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        using var turn = await SyncTurn.TakeAsync($"qbittorrent {instanceId}", progress, ct);
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = _dbContextFactory.CreateDbContext();
        var instance = await db.QbittorrentInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("qBit instance with ID {InstanceId} not found in database.", instanceId);
            return;
        }
        _logger.Log(QuickSync.LogLevel, "Starting synchronization for qBittorrent instance: {Name} ({Url})", instance.Name, instance.Url);

        try
        {
            var cookie = await _client.LoginAsync(instance.Url, instance.Username, instance.Password, ct);

            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching torrents...", Detail = instance.Name });
            var items = await _client.GetTorrentsAsync(instance.Url, cookie, ct);
            var now = DateTime.UtcNow;
            var existing = await db.TorrentRecords
                .Where(t => t.QbittorrentInstanceId == instance.Id)
                .Include(t => t.Files)
                .AsSplitQuery()
                .ToDictionaryAsync(t => t.Hash, StringComparer.OrdinalIgnoreCase, ct);
            if (items.Count == 0 && existing.Count > 0)
                throw new InvalidDataException("qBittorrent returned no torrents. The stored ones were kept.");

            progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Syncing torrents...", Total = items.Count, Detail = instance.Name });
            var current = new List<TorrentRecord>(items.Count);
            var toFetch = new List<TorrentRecord>();
            foreach (var item in items.DistinctBy(t => t.Hash, StringComparer.OrdinalIgnoreCase))
            {
                if (!existing.Remove(item.Hash, out var record))
                {
                    record = new TorrentRecord { Hash = item.Hash, QbittorrentInstanceId = instance.Id };
                    db.TorrentRecords.Add(record);
                }
                // The selected files or their names changed.
                bool filesChanged = record.Size != item.Size || record.ContentPath != item.ContentPath;

                record.Name = item.Name;
                record.SavePath = item.SavePath;
                record.State = item.State;
                record.Size = item.Size;
                record.Ratio = item.Ratio;
                record.Downloaded = item.Downloaded;
                record.Uploaded = item.Uploaded;
                record.AddedOn = item.AddedOn;
                record.CompletionOn = item.CompletionOn;
                record.Category = item.Category;
                record.Tags = item.Tags;
                record.ContentPath = item.ContentPath;
                record.LastUpdated = now;
                current.Add(record);

                if (!record.IsFinished) continue;
                if (item.Files != null) SetFiles(record, item.Files, now);
                else if (forceFullSync || filesChanged || record.Files.Count == 0) toFetch.Add(record);
            }
            db.TorrentRecords.RemoveRange(existing.Values);

            // Older versions give the files of one torrent at a time.
            int fetched = 0;
            foreach (var batch in toFetch.Chunk(10))
            {
                var results = await Task.WhenAll(batch.Select(async record =>
                {
                    try
                    {
                        return await _client.GetTorrentFilesAsync(instance.Url, cookie, record.Hash, ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        // Removed meanwhile, for example. Known files stay, and an unknown list is read next time.
                        _logger.LogWarning(ex, "Could not read the files of torrent {Hash} from {Name}", record.Hash, instance.Name);
                        return null;
                    }
                }));
                foreach (var (record, files) in batch.Zip(results))
                    if (files != null) SetFiles(record, files, now);
                fetched += batch.Length;
                progress?.Report(new SyncProgress { Operation = $"[{instance.Name}] Fetching files...", Current = fetched, Total = toFetch.Count, Detail = batch[^1].Name });
            }

            instance.LastSyncAttempt = DateTime.UtcNow;
            instance.LastSyncError = null;
            instance.LastSync = now;
            await db.SaveChangesAsync(ct);
            _logger.Log(QuickSync.LogLevel, "Successfully synced qBittorrent instance {Name}: {Count} torrents.", instance.Name, current.Count);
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
                    failed.LastSyncError = SyncFailure.Describe(ex, "qBittorrent", failed.Url);
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
    }

    /// <summary>Stores the files that are downloaded, and leaves the ones that did not change alone.</summary>
    private static void SetFiles(TorrentRecord record, List<QbitFile> files, DateTime now)
    {
        var wanted = files.Where(f => f.Priority > 0).DistinctBy(f => f.Name).ToDictionary(f => f.Name, f => f.Size);
        record.Files.RemoveAll(f => !wanted.Remove(f.Name, out var size) || !Keep(f, size));
        record.Files.AddRange(wanted.Select(f => new TorrentFileRecord { TorrentHash = record.Hash, Name = f.Key, Size = f.Value, LastUpdated = now }));

        bool Keep(TorrentFileRecord file, long size)
        {
            if (file.Size != size) (file.Size, file.LastUpdated) = (size, now);
            return true;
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
            .Where(f => f.TorrentHash == hash && f.TorrentRecord.QbittorrentInstanceId == instanceId)
            .ToListAsync(ct);

        if (cached.Any())
        {
            return cached.Select(f => new QbitFile { Name = f.Name, Size = f.Size }).ToList();
        }

        // Fall back to API if not cached
        _logger.LogDebug("No cached files for hash {Hash}, fetching from API.", hash);
        var instance = await db.QbittorrentInstances.FindAsync(new object[] { instanceId }, ct);

        if (instance == null)
        {
            _logger.LogWarning("qBit instance with ID {InstanceId} not found in database.", instanceId);
            return new List<QbitFile>();
        }

        var cookie = await _client.LoginAsync(instance.Url, instance.Username, instance.Password, ct);
        var files = (await _client.GetTorrentFilesAsync(instance.Url, cookie, hash, ct)).Where(f => f.Priority > 0).ToList();

        if (files.Any())
        {
            var torrentRecord = await db.TorrentRecords.FirstOrDefaultAsync(t => t.Hash == hash && t.QbittorrentInstanceId == instanceId, ct);
            if (torrentRecord is { IsFinished: true })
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
                _logger.LogDebug("Cached {Count} files for torrent {Hash} in DB.", files.Count, hash);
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
