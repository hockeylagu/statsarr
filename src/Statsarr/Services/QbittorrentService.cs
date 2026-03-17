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
            var records = torrentItems.Select(t => new TorrentRecord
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
            }).ToList();

            // Also fetch and cache file lists for each torrent
            var allFileRecords = new List<TorrentFileRecord>();
            foreach (var torrent in torrentItems)
            {
                var files = await _client.GetTorrentFilesAsync(instance.Url, cookie, torrent.Hash, ct);
                allFileRecords.AddRange(files.Select(f => new TorrentFileRecord
                {
                    TorrentHash = torrent.Hash,
                    Name = f.Name,
                    Size = f.Size,
                    LastUpdated = now
                }));
            }

            // Atomic update for this instance
            using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var existingTorrents = await db.TorrentRecords
                    .Where(t => t.QbittorrentInstanceId == instance.Id)
                    .ToDictionaryAsync(t => t.Hash, ct);

                var torrentsToUpdate = new List<TorrentRecord>();
                var torrentsToAdd = new List<TorrentRecord>();

                foreach (var torrent in records)
                {
                    if (existingTorrents.TryGetValue(torrent.Hash, out var existing))
                    {
                        // Update existing record
                        existing.Name = torrent.Name;
                        existing.SavePath = torrent.SavePath;
                        existing.State = torrent.State;
                        existing.Size = torrent.Size;
                        existing.Ratio = torrent.Ratio;
                        existing.Downloaded = torrent.Downloaded;
                        existing.Uploaded = torrent.Uploaded;
                        existing.AddedOn = torrent.AddedOn;
                        existing.CompletionOn = torrent.CompletionOn;
                        existing.Category = torrent.Category;
                        existing.Tags = torrent.Tags;
                        existing.ContentPath = torrent.ContentPath;
                        existing.LastUpdated = torrent.LastUpdated;
                        torrentsToUpdate.Add(existing);
                    }
                    else
                    {
                        torrentsToAdd.Add(torrent);
                    }
                }

                // Identify torrents to remove (no longer present in current list)
                var currentHashes = records.Select(r => r.Hash).ToHashSet();
                var torrentsToRemove = existingTorrents.Values.Where(t => !currentHashes.Contains(t.Hash)).ToList();

                // Handle deletions
                if (torrentsToRemove.Any())
                {
                    var hashesToRemove = torrentsToRemove.Select(t => t.Hash).ToList();
                    var filesToRemove = await db.TorrentFileRecords
                        .Where(f => hashesToRemove.Contains(f.TorrentHash))
                        .ToListAsync(ct);
                    db.TorrentFileRecords.RemoveRange(filesToRemove);
                    db.TorrentRecords.RemoveRange(torrentsToRemove);
                }

                // Handle Upserts for TorrentRecords
                db.TorrentRecords.AddRange(torrentsToAdd);

                // We need to save changes to get IDs for new torrents before dealing with files
                await db.SaveChangesAsync(ct);

                // Re-fetch or use existing to get IDs
                var allActiveTorrents = await db.TorrentRecords
                    .Where(t => t.QbittorrentInstanceId == instance.Id)
                    .ToDictionaryAsync(t => t.Hash, ct);

                // Handle Files Upsert
                foreach (var torrent in torrentItems)
                {
                    if (allActiveTorrents.TryGetValue(torrent.Hash, out var torrentRecord))
                    {
                        var incomingFiles = allFileRecords.Where(f => f.TorrentHash == torrent.Hash).ToList();
                        var existingFiles = await db.TorrentFileRecords
                            .Where(f => f.TorrentRecordId == torrentRecord.Id)
                            .ToDictionaryAsync(f => f.Name, ct);

                        foreach (var f in incomingFiles)
                        {
                            if (existingFiles.TryGetValue(f.Name, out var existingFile))
                            {
                                existingFile.Size = f.Size;
                                existingFile.LastUpdated = f.LastUpdated;
                                existingFile.TorrentHash = f.TorrentHash; // Keep in sync
                            }
                            else
                            {
                                f.TorrentRecordId = torrentRecord.Id;
                                db.TorrentFileRecords.Add(f);
                            }
                        }

                        // Remove files no longer in the torrent
                        var incomingFileNames = incomingFiles.Select(f => f.Name).ToHashSet();
                        var filesToDelete = existingFiles.Values.Where(f => !incomingFileNames.Contains(f.Name)).ToList();
                        db.TorrentFileRecords.RemoveRange(filesToDelete);
                    }
                }

                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                _logger.LogInformation("Successfully synced {Count} torrents (and {FileCount} files) for instance {Name}.", records.Count, allFileRecords.Count, instance.Name);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(ct);
                _logger.LogError(ex, "Error updating database for qBit instance {Name}", instance.Name);
                throw;
            }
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
