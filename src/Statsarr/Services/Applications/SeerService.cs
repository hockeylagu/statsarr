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
            var isDelta = !forceFullSync && config.SeerLastSync.HasValue;
            var thresholdDate = isDelta ? config.SeerLastSync!.Value.AddHours(-1) : DateTime.MinValue;
            var staleIds = !isDelta
                ? await db.SeerRequestRecords.Select(r => r.ExternalId).ToHashSetAsync(ct)
                : new HashSet<int>();

            progress?.Report(new SyncProgress { Operation = "Fetching Seer requests...", Detail = "Starting..." });
            int skip = 0;
            int take = 100;
            bool hasMore = true;

            // Ordered by modified DESC via sort=modified&sortDirection=desc so delta sync can stop
            // once records are older than thresholdDate (full sync scans all pages to prune deletions).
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
                    var seasons = r.Seasons == null ? null : string.Join(",", r.Seasons.Select(x => x.SeasonNumber));
                    var available = r.Media?.Status == 5 || (r.Seasons?.Count > 0 && r.Seasons.All(x => x.Status == 5));
                    var fulfilled = r.Media?.MediaAddedAt is DateTime added && added >= r.CreatedAt ? added : (DateTime?)null;
                    if (existingRecords.TryGetValue(r.Id, out var existing))
                    {
                        existing.RequestedSeasons = seasons;
                        existing.Available = available;
                        existing.FulfilledAt = available ? existing.FulfilledAt ?? fulfilled : null;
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
                            RequestedSeasons = seasons,
                            Available = available,
                            FulfilledAt = available ? fulfilled : null,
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

                var reachedOlderThanDelta = isDelta && page.Results.Any(r => r.UpdatedAt > DateTime.MinValue && r.UpdatedAt < thresholdDate);
                if (page.Results.Count < take || reachedOlderThanDelta)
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

            config.SeerLastAttempt = DateTime.UtcNow;
            config.SeerLastError = null;
            config.SeerLastSync = now;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation("Successfully synced Seer: {RequestCount} requests.", skip);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during Seer synchronization.");
            if (!ct.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.AppConfigs.FirstOrDefaultAsync();
                if (failed != null)
                {
                    failed.SeerLastAttempt = DateTime.UtcNow;
                    failed.SeerLastError = ex.GetType().Name;
                    await failedDb.SaveChangesAsync();
                }
            }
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
