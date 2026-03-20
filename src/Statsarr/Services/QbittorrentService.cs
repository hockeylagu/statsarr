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

    public async Task SyncInstanceTorrentsAsync(int instanceId, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting sync for qBit instance ID: {InstanceId}", instanceId);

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
                return;
            }

            var torrentItems = await _client.GetTorrentsAsync(instance.Url, cookie, ct);

            var now = DateTime.UtcNow;

            // 1. Get existing torrents for this instance
            var existingTorrents = await db.TorrentRecords
                .Where(t => t.QbittorrentInstanceId == instance.Id)
                .ToDictionaryAsync(t => t.Hash, ct);

            var seenHashes = new HashSet<string>();
            var activeTorrentRecords = new List<TorrentRecord>();

            // 2. Upsert Torrents
            foreach (var t in torrentItems)
            {
                seenHashes.Add(t.Hash);
                if (existingTorrents.TryGetValue(t.Hash, out var existing))
                {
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
                    activeTorrentRecords.Add(existing);
                }
                else
                {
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
            foreach (var torrentRecord in activeTorrentRecords)
            {
                // Optimization: Skip file sync if we already have files and the torrent is finished/seeding
                // This avoids N+1 API calls for large libraries of finished torrents.
                bool hasFiles = await db.TorrentFileRecords.AnyAsync(f => f.TorrentRecordId == torrentRecord.Id, ct);
                bool isFinished = torrentRecord.State.Contains("UP", StringComparison.OrdinalIgnoreCase) || 
                                 torrentRecord.State.Equals("pausedUP", StringComparison.OrdinalIgnoreCase);

                if (hasFiles && isFinished)
                {
                    continue;
                }

                _logger.LogInformation("Syncing files for torrent: {Name}", torrentRecord.Name);
                var files = await _client.GetTorrentFilesAsync(instance.Url, cookie, torrentRecord.Hash, ct);
                
                var existingFiles = await db.TorrentFileRecords
                    .Where(f => f.TorrentRecordId == torrentRecord.Id)
                    .ToDictionaryAsync(f => f.Name, ct);

                var seenFileNames = new HashSet<string>();
                foreach (var f in files)
                {
                    seenFileNames.Add(f.Name);
                    if (existingFiles.TryGetValue(f.Name, out var existingFile))
                    {
                        existingFile.Size = f.Size;
                        existingFile.LastUpdated = now;
                        existingFile.TorrentHash = torrentRecord.Hash;
                    }
                    else
                    {
                        db.TorrentFileRecords.Add(new TorrentFileRecord
                        {
                            TorrentHash = torrentRecord.Hash,
                            Name = f.Name,
                            Size = f.Size,
                            LastUpdated = now,
                            TorrentRecordId = torrentRecord.Id
                        });
                    }
                }

                var filesToRemove = existingFiles.Values.Where(f => !seenFileNames.Contains(f.Name)).ToList();
                if (filesToRemove.Any())
                {
                    db.TorrentFileRecords.RemoveRange(filesToRemove);
                }
            }

            instance.LastSync = now;
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Successfully synced {Count} torrents for instance {Name}.", activeTorrentRecords.Count, instance.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error during sync for qBit instance {Name}", instance.Name);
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
