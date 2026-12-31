using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Helpers;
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

    private const int NewestPlays = 100;

    public Task SyncHistoryAsync(IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default) =>
        SyncAsync(false, progress, cancellationToken);

    public Task RefreshAsync(CancellationToken cancellationToken = default) => SyncAsync(true, null, cancellationToken);

    private async Task SyncAsync(bool quick, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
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

        _logger.Log(QuickSync.LogLevel, "Starting synchronization for Tautulli...");

        try
        {
            var newest = quick && config.HistoryImported && config.TautulliLastSync != null
                ? await FetchNewestAsync(db, config.TautulliUrl, config.TautulliApiKey, cancellationToken) : null;
            var (entries, complete) = newest != null ? (newest, false)
                : await FetchHistoryAsync(config.TautulliUrl, config.TautulliApiKey, progress, cancellationToken);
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
            if (newest == null && (stored.Count > 0 && entries.Count == 0 || stored.Count >= 20 && gone.Count * 2 > stored.Count))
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

            // Someone can get another name in Tautulli, also for plays that this sync did not read. The last play knows it.
            var names = entries.Values.OrderBy(e => e.Date).GroupBy(e => e.User ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.Last().FriendlyName) ? g.Key : g.Last().FriendlyName.Trim(), StringComparer.OrdinalIgnoreCase);
            foreach (var record in db.TautulliHistoryRecords.Local)
                record.DisplayName = names.GetValueOrDefault(record.User) ?? record.DisplayName ?? record.User;

            db.ChangeTracker.DetectChanges();
            int upsertedCount = db.ChangeTracker.Entries<TautulliHistoryRecord>().Count(e => e.State != EntityState.Unchanged);

            config.HistoryImported = true;
            config.TautulliLastAttempt = DateTime.UtcNow;
            config.TautulliLastError = null;
            config.TautulliLastSync = DateTime.UtcNow;

            await db.SaveChangesAsync(cancellationToken);

            _logger.Log(QuickSync.LogLevel, "Successfully synced Tautulli: {Count} plays changed, {Total} in total.", upsertedCount, entries.Count);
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
                    failed.TautulliLastError = SyncFailure.Describe(ex, "Tautulli", failed.TautulliUrl);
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
        // Oldest first, so a play that ends during the sync doesn't shift the pages.
        var parameters = Parameters("asc");

        var seen = new HashSet<long>();
        var plays = new Dictionary<long, TautulliHistoryEntry>();
        for (int start = 0; ; start += length)
        {
            progress?.Report(new SyncProgress { Operation = "Fetching Tautulli history...", Detail = $"{seen.Count} plays" });
            var page = await _tautulliClient.GetHistoryAsync(url, apiKey, start, length, parameters, cancellationToken)
                ?? throw new InvalidDataException("Missing history response.");

            foreach (var entry in page.Data)
            {
                if (IdOf(entry) is not { } playId) continue;
                seen.Add(playId);
                if (IsTitle(entry)) plays[playId] = entry;
            }

            if (page.Data.Count < length) return (plays, seen.Count >= page.RecordsFiltered);
        }
    }

    /// <summary>Null when the newest plays don't reach the ones that are stored, or most of those are gone.</summary>
    private async Task<Dictionary<long, TautulliHistoryEntry>?> FetchNewestAsync(AppDbContext db, string url, string apiKey, CancellationToken ct)
    {
        var page = await _tautulliClient.GetHistoryAsync(url, apiKey, 0, NewestPlays, Parameters("desc"), ct)
            ?? throw new InvalidDataException("Missing history response.");
        var stored = await db.TautulliHistoryRecords.CountAsync(ct);
        var last = await db.TautulliHistoryRecords.MaxAsync(r => (DateTime?)r.WatchedAt, ct);
        // The names of everyone are in the whole history only.
        if (await db.TautulliHistoryRecords.AnyAsync(r => r.DisplayName == null, ct)) return null;
        if (page.RecordsFiltered * 2 < stored || !page.Data.Any(e => e.Date.HasValue && ToUtc(e.Date.Value) <= last)) return null;
        return page.Data.Where(e => IdOf(e) != null && IsTitle(e)).DistinctBy(IdOf).ToDictionary(e => IdOf(e)!.Value);
    }

    private static Dictionary<string, string> Parameters(string direction) => new()
    {
        // A viewing that was stopped and resumed is one play, with its total time and highest percentage.
        ["grouping"] = "1",
        // Both default to settings that would add plays in progress or leave out archived users.
        ["include_activity"] = "0",
        ["include_archived"] = "1",
        ["order_column"] = "date",
        ["order_dir"] = direction
    };

    // reference_id is the first part of a play and stays the same when it is resumed; row_id doesn't.
    private static long? IdOf(TautulliHistoryEntry entry) => entry.ReferenceId ?? entry.RowId;

    // Live TV and music have no title in the libraries.
    private static bool IsTitle(TautulliHistoryEntry entry) =>
        entry.Date.HasValue && entry.RatingKey > 0 && entry.Live != 1 && entry.MediaType is "movie" or "episode";

    private static DateTime ToUtc(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    public async Task<List<TautulliHistoryRecord>> GetHistoryRecordsAsync(CancellationToken cancellationToken = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.TautulliHistoryRecords
            .AsNoTracking()
            .OrderByDescending(r => r.WatchedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        try
        {
            await _tautulliClient.TestConnectionAsync(url, apiKey, ct);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Error testing Tautulli connection for URL: {Url}", url);
            return SyncFailure.Describe(ex, "Tautulli", url);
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
