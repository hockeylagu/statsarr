using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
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

            // Atomic update for this instance
            using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var oldRecords = await db.TorrentRecords
                    .Where(t => t.QbittorrentInstanceId == instance.Id)
                    .ToListAsync(ct);

                db.TorrentRecords.RemoveRange(oldRecords);
                db.TorrentRecords.AddRange(records);
                
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                
                _logger.LogInformation("Successfully synced {Count} torrents for instance {Name}.", records.Count, instance.Name);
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
}
