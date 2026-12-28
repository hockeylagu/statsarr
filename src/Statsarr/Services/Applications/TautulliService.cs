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
    private readonly IMatchStore? _matchStore;

    public TautulliService(ITautulliClient tautulliClient, IDbContextFactory<AppDbContext> dbContextFactory, ILogger<TautulliService> logger, IMatchStore? matchStore = null)
    {
        _tautulliClient = tautulliClient;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public async Task SyncHistoryAsync(IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var turn = await SyncTurn.TakeAsync("tautulli", progress, cancellationToken);
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, cancellationToken);

        if (config == null || string.IsNullOrWhiteSpace(config.TautulliUrl) || string.IsNullOrWhiteSpace(config.TautulliApiKey))
        {
            _logger.LogWarning("Tautulli configuration is missing or incomplete.");
            return;
        }

        _logger.LogInformation("Starting synchronization for Tautulli...");

        try
        {
            var (entries, complete) = await FetchHistoryAsync(config.TautulliUrl, config.TautulliApiKey, progress, cancellationToken);
            using var plays = await SyncTurn.TakeAsync(SyncTurn.Plays, progress, cancellationToken);
            var stored = await db.TautulliHistoryRecords.ToListAsync(cancellationToken);

            // When most stored plays are gone, Tautulli was reset or answers wrongly, and following it would
            // make watched titles look unwatched. A stored play is still there when one of the parts of a play
            // has its id and the time fits; the time tells apart ids that are used again after a reset.
            var parts = new Dictionary<long, TautulliHistoryEntry>();
            foreach (var (id, entry) in entries)
            {
                parts[id] = entry;
                foreach (var part in (entry.GroupIds ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
                    if (long.TryParse(part, out var partId)) parts[partId] = entry;
            }
            var gone = stored.Where(r => !parts.TryGetValue(r.TautulliRowId, out var e) ||
                r.WatchedAt < ToUtc(e.Started ?? e.Date!.Value) || r.WatchedAt > ToUtc(e.Date!.Value)).ToList();
            if (stored.Count > 0 && entries.Count == 0 || stored.Count >= 20 && gone.Count * 2 > stored.Count)
                throw new InvalidOperationException($"Tautulli no longer has {gone.Count} of the {stored.Count} stored plays. If that is right, clear the Tautulli data and sync again.");

            var plexKeys = await PlexKeyResolver.LoadAsync(db, cancellationToken);
            var storedById = new Dictionary<long, TautulliHistoryRecord>();
            foreach (var record in stored)
            {
                // Rows that a changing history made us miss are kept until the next sync.
                if (!storedById.TryAdd(record.TautulliRowId, record) || complete && !entries.ContainsKey(record.TautulliRowId))
                    db.TautulliHistoryRecords.Remove(record);
            }

            foreach (var (playId, entry) in entries)
            {
                if (!storedById.TryGetValue(playId, out var record))
                    db.TautulliHistoryRecords.Add(record = new TautulliHistoryRecord { TautulliRowId = playId });
                record.User = entry.User ?? string.Empty;
                record.UserId = entry.UserId ?? 0;
                record.WatchedAt = ToUtc(entry.Date!.Value);
                record.Duration = entry.Duration ?? 0;
                record.PercentComplete = entry.PercentComplete ?? 0;
                record.MediaType = entry.MediaType;
                var isEpisode = entry.MediaType == "episode";
                record.Title = (isEpisode ? entry.GrandparentTitle : entry.Title) ?? string.Empty;
                record.Year = isEpisode ? null : entry.Year;
                record.SeasonNumber = isEpisode ? entry.ParentMediaIndex : null;
                record.EpisodeNumber = isEpisode ? entry.MediaIndex : null;
                record.PlexKey = entry.RatingKey!.Value.ToString();
                record.PlexKey = plexKeys.Resolve(record);
            }

            db.ChangeTracker.DetectChanges();
            int upsertedCount = db.ChangeTracker.Entries<TautulliHistoryRecord>().Count(e => e.State != EntityState.Unchanged);

            config.HistoryImported = true;
            config.TautulliLastAttempt = DateTime.UtcNow;
            config.TautulliLastError = null;
            config.TautulliLastSync = DateTime.UtcNow;

            await db.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Successfully synced Tautulli: {Count} plays changed, {Total} in total.", upsertedCount, entries.Count);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during Tautulli synchronization.");
            if (!cancellationToken.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1);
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

    // The whole history is read each time: Tautulli can correct the Plex id of old plays, or delete them,
    // and neither shows up when asking only for recent ones.
    private async Task<(Dictionary<long, TautulliHistoryEntry> Plays, bool Complete)> FetchHistoryAsync(
        string url, string apiKey, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        const int length = 1000;
        var parameters = new Dictionary<string, string>
        {
            // A viewing that was stopped and resumed is one play, with its total time and highest percentage.
            ["grouping"] = "1",
            // Both default to settings that would add plays in progress or leave out archived users.
            ["include_activity"] = "0",
            ["include_archived"] = "1",
            // Oldest first, so a play that ends during the sync doesn't shift the pages.
            ["order_column"] = "date",
            ["order_dir"] = "asc"
        };

        var seen = new HashSet<long>();
        var plays = new Dictionary<long, TautulliHistoryEntry>();
        for (int start = 0; ; start += length)
        {
            progress?.Report(new SyncProgress { Operation = "Fetching Tautulli history...", Detail = $"{seen.Count} plays" });
            var page = await _tautulliClient.GetHistoryAsync(url, apiKey, start, length, parameters, cancellationToken)
                ?? throw new InvalidDataException("Missing history response.");

            foreach (var entry in page.Data)
            {
                // reference_id is the first part of a play and stays the same when it is resumed; row_id doesn't.
                if ((entry.ReferenceId ?? entry.RowId) is not { } playId) continue;
                seen.Add(playId);
                // Live TV and music have no title in the libraries.
                if (entry.Date.HasValue && entry.RatingKey > 0 && entry.Live != 1 &&
                    entry.MediaType is "movie" or "episode")
                    plays[playId] = entry;
            }

            if (page.Data.Count < length) return (plays, seen.Count >= page.RecordsFiltered);
        }
    }

    private static DateTime ToUtc(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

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
            _logger.LogWarning(ex, "Error testing Tautulli connection for URL: {Url}", url);
            return false;
        }
    }
    public async Task ClearAllHistoryAsync(CancellationToken cancellationToken = default)
    {
        using var plays = await SyncTurn.TakeAsync(SyncTurn.Plays, null, cancellationToken);
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await db.AppConfigs.ExecuteUpdateAsync(set => set.SetProperty(c => c.HistoryImported, false)
            .SetProperty(c => c.TautulliLastSync, (DateTime?)null), cancellationToken);
        await db.TautulliHistoryRecords.ExecuteDeleteAsync(cancellationToken);
        _logger.LogInformation("Successfully cleared all Tautulli history from the database.");
    }
}
