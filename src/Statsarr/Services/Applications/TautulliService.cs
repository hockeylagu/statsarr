using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public class TautulliService : ITautulliService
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

    public async Task SyncHistoryAsync(bool fullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var config = await db.AppConfigs.FirstOrDefaultAsync(cancellationToken);

        if (config == null || string.IsNullOrWhiteSpace(config.TautulliUrl) || string.IsNullOrWhiteSpace(config.TautulliApiKey))
        {
            _logger.LogWarning("Tautulli configuration is missing or incomplete.");
            return;
        }

        _logger.LogInformation("Starting synchronization for Tautulli...");

        try
        {
            int upsertedCount = 0;
            int start = 0;
            const int length = 500;
            bool keepFetching = true;

            // Explicitly disable server-side play grouping so row_ids stay deterministic
            // (DeletionRuleService handles 24h session deduplication).
            var extraParams = new Dictionary<string, string>
            {
                ["grouping"] = "0"
            };
            if (!fullSync && config.HistoryImported && config.TautulliLastSync.HasValue)
            {
                // Tautulli evaluates 'after' (YYYY-MM-DD) in its local server timezone while LastSync is UTC.
                // Subtract 1 day so plays near midnight are never skipped; upsert deduplicates by TautulliRowId.
                extraParams["after"] = config.TautulliLastSync.Value.AddDays(-1).ToString("yyyy-MM-dd");
            }

            progress?.Report(new SyncProgress { Operation = "Fetching Tautulli history...", Detail = "Starting..." });
            while (keepFetching)
            {
                progress?.Report(new SyncProgress { Operation = "Fetching Tautulli history...", Detail = $"Start: {start}" });
                var historyData = await _tautulliClient.GetHistoryAsync(config.TautulliUrl, config.TautulliApiKey, start, length, extraParams, cancellationToken);

                if (historyData == null) throw new InvalidDataException("Missing history response.");
                if (!historyData.Data.Any())
                {
                    break;
                }

                var validEntries = historyData.Data.Where(h => h.RowId.HasValue && h.Date.HasValue).ToList();
                var rowIds = validEntries.Select(h => h.RowId!.Value).ToList();

                var existingRecords = await db.TautulliHistoryRecords
                    .Where(r => rowIds.Contains(r.TautulliRowId))
                    .ToDictionaryAsync(r => r.TautulliRowId, cancellationToken);

                foreach (var entry in validEntries)
                {
                    long rowId = entry.RowId!.Value;
                    int percentComplete = entry.PercentComplete ?? 0;
                    int duration = entry.Duration ?? 0;

                    if (existingRecords.TryGetValue(rowId, out var existing))
                    {
                        // Update existing if needed
                        bool modified = false;
                        if (existing.PercentComplete != percentComplete)
                        {
                            existing.PercentComplete = percentComplete;
                            modified = true;
                        }
                        if (existing.Duration != duration)
                        {
                            existing.Duration = duration;
                            modified = true;
                        }

                        if (modified)
                        {
                            upsertedCount++;
                        }
                    }
                    else
                    {
                        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord
                        {
                            TautulliRowId = rowId,
                            PlexKey = (entry.RatingKey ?? 0).ToString(),
                            User = entry.User,
                            UserId = entry.UserId ?? 0,
                            WatchedAt = DateTimeOffset.FromUnixTimeSeconds(entry.Date!.Value).UtcDateTime,
                            Duration = duration,
                            PercentComplete = percentComplete,
                            MediaType = entry.MediaType
                        });
                        upsertedCount++;
                    }
                }

                await db.SaveChangesAsync(cancellationToken);

                if (historyData.Data.Count < length)
                {
                    keepFetching = false;
                }
                else
                {
                    start += length;
                }

                // If we are doing a delta sync and we've reached a point where all entries in the batch were already known and older than our sync, 
                // we could potentially stop early. But Tautulli 'after' filter is already doing the heavy lifting on the server side.
                // We'll just continue until the API returns fewer than 'length' records or no records.
            }

            config.HistoryImported = true;
            config.TautulliLastAttempt = DateTime.UtcNow;
            config.TautulliLastError = null;
            config.TautulliLastSync = DateTime.UtcNow;

            await db.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Successfully synced Tautulli: {Count} records updated.", upsertedCount);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during Tautulli synchronization.");
            if (!cancellationToken.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.AppConfigs.FirstOrDefaultAsync();
                if (failed != null)
                {
                    failed.TautulliLastAttempt = DateTime.UtcNow;
                    failed.TautulliLastError = ex.GetType().Name;
                    await failedDb.SaveChangesAsync();
                }
            }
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

    public async Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        try
        {
            var result = await _tautulliClient.TestConnectionAsync(url, apiKey, ct);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing Tautulli connection for URL: {Url}", url);
            return false;
        }
    }
    public async Task ClearAllHistoryAsync(CancellationToken cancellationToken = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await db.AppConfigs.ExecuteUpdateAsync(set => set.SetProperty(c => c.HistoryImported, false)
            .SetProperty(c => c.TautulliLastSync, (DateTime?)null), cancellationToken);
        await db.TautulliHistoryRecords.ExecuteDeleteAsync(cancellationToken);
        _logger.LogInformation("Successfully cleared all Tautulli history from the database.");
    }
}
