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
        var thresholdDate = (forceFullSync ? DateTime.MinValue : config.SeerLastSync?.AddHours(-1)) ?? DateTime.MinValue;
        bool fullScanCompleted = false;

        var staleIds = await db.SeerRequestRecords.Select(r => r.ExternalId).ToHashSetAsync(ct);

        progress?.Report(new SyncProgress { Operation = "Fetching Seer requests...", Detail = "Starting..." });
        int skip = 0;
        int take = 100;
        bool hasMore = true;
        progress?.Report(new SyncProgress { Operation = "Fetching Seer requests...", Detail = "Starting..." });
        while (hasMore)
        {
            progress?.Report(new SyncProgress { Operation = "Fetching Seer requests...", Detail = $"Skip: {skip}" });
            var page = await _client.GetRequestsAsync(config.SeerUrl, config.SeerApiKey, skip, take, ct);
            if (page.Results == null || !page.Results.Any())
            {
                break;
            }

            var externalIds = page.Results.Select(r => r.Id).ToList();
            var existingRecords = await db.SeerRequestRecords
                .Where(r => externalIds.Contains(r.ExternalId))
                .ToDictionaryAsync(r => r.ExternalId, ct);

            foreach (var r in page.Results)
            {
                staleIds.Remove(r.Id);
                if (existingRecords.TryGetValue(r.Id, out var existing))
                {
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

            // Check for delta sync early exit
            if (page.Results.Any(r => (r.UpdatedAt > thresholdDate || r.CreatedAt > thresholdDate) == false) && skip > 0)
            {
                // This logic is a bit crude: if ANY item in the page is old, we could stop if we were sure of order.
                // But Overseerr might have older requests updated recently. 
                // A better check: if the ENTIRE page is older than threshold AND we've seen items already in DB.
                if (page.Results.All(r => r.UpdatedAt < thresholdDate && r.CreatedAt < thresholdDate))
                {
                    hasMore = false;
                }
            }

            if (!hasMore || page.Results.Count < take)
            {
                fullScanCompleted = !hasMore && page.Results.Count < take; // This is actually complex. 
                // Let's just say if we break because of hasMore, it's NOT a full scan.
                hasMore = false;
            }
            else
            {
                skip += take;
            }
        }

        if (fullScanCompleted && staleIds.Any())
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
