using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class SeerService : ISeerService
{
    private readonly ISeerClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<SeerService> _logger;

    public SeerService(
        ISeerClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<SeerService> logger)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    public async Task SyncRequestsAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var config = await db.AppConfigs.FirstOrDefaultAsync(ct);

        if (config == null || string.IsNullOrEmpty(config.SeerUrl) || string.IsNullOrEmpty(config.SeerApiKey))
        {
            _logger.LogWarning("Seer configuration is missing or incomplete.");
            return;
        }

        try
        {
            _logger.LogInformation("Starting synchronization for Seer...");

            var now = DateTime.UtcNow;
            var staleIds = forceFullSync 
                ? await db.SeerRequestRecords.Select(r => r.ExternalId).ToHashSetAsync(ct) 
                : new HashSet<int>();

            progress?.Report(new SyncProgress { Operation = "Fetching Seer requests...", Detail = "Starting..." });
            int skip = 0;
            int take = 100;
            bool hasMore = true;

            // Get the highest external ID currently in the database to detect new items
            var lastSyncedId = await db.SeerRequestRecords.AnyAsync(ct) 
                ? await db.SeerRequestRecords.MaxAsync(r => r.ExternalId, ct) 
                : 0;

            while (hasMore)
            {
                progress?.Report(new SyncProgress { Operation = "Fetching Seer requests...", Detail = $"Skip: {skip}" });
                var page = await _client.GetRequestsAsync(config.SeerUrl, config.SeerApiKey, skip, take, ct);
                if (page.Results == null || !page.Results.Any())
                {
                    break;
                }

                // If not forcing a full sync, check if the newest request on this page is already synced and up-to-date
                if (!forceFullSync && lastSyncedId > 0 && skip == 0)
                {
                    var newest = page.Results.First();
                    // If the newest request ID on this page is less than or equal to our last synced ID,
                    // and we already have it in the database with the same UpdatedAt, we can skip the rest of the sync!
                    var existingNewest = await db.SeerRequestRecords.FirstOrDefaultAsync(r => r.ExternalId == newest.Id, ct);
                    if (existingNewest != null && existingNewest.UpdatedAt == newest.UpdatedAt)
                    {
                        _logger.LogInformation("Seer is already up-to-date. No new or updated requests detected.");
                        break;
                    }
                }

                var externalIds = page.Results.Select(r => r.Id).ToList();
                var existingRecords = await db.SeerRequestRecords
                    .Where(r => externalIds.Contains(r.ExternalId))
                    .ToDictionaryAsync(r => r.ExternalId, ct);

                bool stopSync = false;

                foreach (var r in page.Results)
                {
                    staleIds.Remove(r.Id);
                    if (existingRecords.TryGetValue(r.Id, out var existing))
                    {
                        // If we are not forcing a full sync, and we encounter a record that is already up-to-date,
                        // we can stop syncing because the rest of the items (older than this one) are also up-to-date.
                        if (!forceFullSync && existing.UpdatedAt == r.UpdatedAt && existing.Status == r.Status)
                        {
                            stopSync = true;
                            continue;
                        }

                        existing.Status = r.Status;
                        existing.UpdatedAt = r.UpdatedAt;
                        existing.RequestedByUsername = r.RequestedBy.Username;
                        existing.PlexUsername = r.RequestedBy.PlexUsername;
                        if (r.Media != null)
                        {
                            existing.TmdbId = r.Media.TmdbId;
                            existing.TvdbId = r.Media.TvdbId;
                            existing.MediaType = r.Media.MediaType;
                        }
                        existing.LastUpdated = now;
                    }
                    else
                    {
                        db.SeerRequestRecords.Add(new SeerRequestRecord
                        {
                            ExternalId = r.Id,
                            Status = r.Status,
                            CreatedAt = r.CreatedAt,
                            UpdatedAt = r.UpdatedAt,
                            RequestedByUsername = r.RequestedBy.Username,
                            PlexUsername = r.RequestedBy.PlexUsername,
                            TmdbId = r.Media?.TmdbId,
                            TvdbId = r.Media?.TvdbId,
                            MediaType = r.Media?.MediaType ?? string.Empty,
                            Title = r.Media?.MediaType == "movie" ? "Movie Request" : "TV Request", 
                            LastUpdated = now
                        });
                    }
                }

                await db.SaveChangesAsync(ct);

                if (stopSync)
                {
                    _logger.LogInformation("Reached already-synced Seer requests. Stopping delta sync.");
                    hasMore = false;
                }
                else if (page.Results.Count < take)
                {
                    hasMore = false;
                }
                else
                {
                    skip += take;
                }
            }

            if (staleIds.Any())
            {
                _logger.LogInformation("Removing {Count} stale Seer requests...", staleIds.Count);
                await db.SeerRequestRecords.Where(r => staleIds.Contains(r.ExternalId)).ExecuteDeleteAsync(ct);
            }

            config.SeerLastSync = now;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation("Successfully synced Seer: {RequestCount} requests.", skip);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error during Seer synchronization.");
            throw;
        }
    }

    public async Task<List<SeerRequestRecord>> GetRequestRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.SeerRequestRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        try
        {
            return await _client.TestConnectionAsync(url, apiKey, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing Seer connection for URL: {Url}", url);
            return false;
        }
    }

    public async Task ClearAllRequestsAsync(CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        await db.SeerRequestRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("Successfully cleared all Seer requests from the database.");
    }
}
