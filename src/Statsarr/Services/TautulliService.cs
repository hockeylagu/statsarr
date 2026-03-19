using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Clients;
using Statsarr.Data;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public class TautulliService
{
    private readonly ITautulliClient _tautulliClient;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<TautulliService> _logger;

    public TautulliService(ITautulliClient tautulliClient, IDbContextFactory<AppDbContext> dbContextFactory, ILogger<TautulliService> logger)
    {
        _tautulliClient = tautulliClient;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    public async Task SyncHistoryAsync(CancellationToken cancellationToken = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var config = await db.AppConfigs.FirstOrDefaultAsync(cancellationToken);

        if (config == null || string.IsNullOrWhiteSpace(config.TautulliUrl) || string.IsNullOrWhiteSpace(config.TautulliApiKey))
        {
            _logger.LogWarning("Tautulli is not configured. Skipping history sync.");
            return;
        }

        _logger.LogInformation("Starting Tautulli history sync...");

        try
        {
            // For now, let's just fetch the last 100 entries. 
            // In a real scenario, we might want to iterate until we find a record we already have.
            var historyData = await _tautulliClient.GetHistoryAsync(config.TautulliUrl, config.TautulliApiKey, 0, 100, cancellationToken);
            
            if (historyData == null || !historyData.Data.Any())
            {
                _logger.LogInformation("No Tautulli history found.");
                return;
            }

            int upsertedCount = 0;
            foreach (var entry in historyData.Data)
            {
                var existing = await db.TautulliHistoryRecords
                    .FirstOrDefaultAsync(r => r.TautulliRowId == entry.RowId, cancellationToken);

                if (existing == null)
                {
                    db.TautulliHistoryRecords.Add(new TautulliHistoryRecord
                    {
                        TautulliRowId = entry.RowId,
                        PlexKey = entry.RatingKey?.ToString() ?? string.Empty,
                        User = entry.User,
                        UserId = entry.UserId,
                        WatchedAt = DateTimeOffset.FromUnixTimeSeconds(entry.Date).UtcDateTime,
                        Duration = entry.Duration,
                        PercentComplete = entry.PercentComplete,
                        MediaType = entry.MediaType,
                        LibraryKey = entry.LibraryName // Tautulli library_name as library key for now
                    });
                    upsertedCount++;
                }
                else
                {
                    // Update existing if needed (e.g., if watched status changed, though unlikely for history rows)
                    existing.PercentComplete = entry.PercentComplete;
                    existing.Duration = entry.Duration;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Tautulli history sync completed. Upserted {Count} records.", upsertedCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error syncing Tautulli history");
            throw;
        }
    }

    public async Task<List<TautulliHistoryRecord>> GetHistoryRecordsAsync(CancellationToken cancellationToken = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.TautulliHistoryRecords
            .OrderByDescending(r => r.WatchedAt)
            .ToListAsync(cancellationToken);
    }
}
