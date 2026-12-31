using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class RetentionPolicyService : IRetentionPolicyService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IMatchStore _matchStore;
    private readonly ILogger _logger;

    public RetentionPolicyService(IDbContextFactory<AppDbContext> dbContextFactory, IMatchStore matchStore, ILogger<RetentionPolicyService> logger)
    {
        _dbContextFactory = dbContextFactory;
        _matchStore = matchStore;
        _logger = logger;
    }

    private void LogSet(RetentionPolicyRecord record, string before)
    {
        var choice = Choice(record);
        _logger.LogInformation("{Choice}: {Title}{Reason}{Before}", char.ToUpperInvariant(choice[0]) + choice[1..], record.Title,
            string.IsNullOrWhiteSpace(record.Notes) ? "" : $", {record.Notes}", before.Length == 0 || before == choice ? "" : $" (was {before})");
    }

    private void LogRemoved(IEnumerable<RetentionPolicyRecord> records)
    {
        foreach (var record in records)
            if (record.StableKey.StartsWith(TitleKeys.SkipPrefix)) _logger.LogInformation("Back in Next seasons: {Title}", record.Title);
            else _logger.LogInformation("No longer {Choice}: {Title}", Choice(record), record.Title);
    }

    private static string Choice(RetentionPolicyRecord record)
    {
        var until = record.KeepUntilDate is { } day ? $" until {day:yyyy-MM-dd}" : "";
        if (record.StableKey.StartsWith(TitleKeys.SkipPrefix)) return "left out of Next seasons" + until;
        return record.Policy switch
        {
            RetentionPolicyType.Delete => "marked for deletion",
            RetentionPolicyType.HighReplayValue => "kept for its high replay value",
            RetentionPolicyType.Disposable => "disposable",
            RetentionPolicyType.Standard => "standard",
            _ => "kept" + (until.Length > 0 ? until : " forever")
        };
    }

    // Every title that a choice was about, or is now, gets another score. Only what this call changed can be taken back with it.
    private async Task<Func<Task>> SaveAsync(AppDbContext db, CancellationToken ct)
    {
        var changes = db.ChangeTracker.Entries<RetentionPolicyRecord>().Where(e => e.State != EntityState.Unchanged)
            .Select(e => new Change(e.Entity.StableKey, e.State == EntityState.Added ? null : (RetentionPolicyRecord)e.OriginalValues.ToObject(),
                e.State == EntityState.Deleted ? null : (RetentionPolicyRecord)e.CurrentValues.ToObject())).ToList();
        var keys = db.ChangeTracker.Entries<RetentionPolicyRecord>().Where(e => e.State != EntityState.Unchanged)
            .SelectMany(e => e.State == EntityState.Added ? TitleKeys.PolicyKeys(e.Entity) : TitleKeys.PolicyKeys(e.Entity).Concat(TitleKeys.PolicyKeys((RetentionPolicyRecord)e.OriginalValues.ToObject())))
            .Distinct().ToList();
        await _matchStore.SaveChoiceAsync(db, keys, ct);
        return () => UndoAsync(changes);
    }

    public async Task<List<RetentionPolicyRecord>> GetPoliciesAsync(CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        return await db.RetentionPolicies.AsNoTracking().OrderBy(p => p.Title).ToListAsync(ct);
    }

    public async Task SetPolicyAsync(
        MatchedMediaEntry entry,
        RetentionPolicyType policy,
        DateOnly? keepUntilDate = null,
        string? notes = null,
        CancellationToken ct = default)
    {
        var stableKey = ResolveStableKey(entry);
        var mediaType = ResolveMediaType(entry);
        var title = ResolveDisplayTitle(entry);

        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        if (policy == RetentionPolicyType.KeepUntilDate && !keepUntilDate.HasValue)
            throw new ArgumentException("Select a retention date.");
        var keys = TitleKeys.Identities(entry);
        var all = await db.RetentionPolicies.ToListAsync(ct);
        // A choice made here replaces an earlier "remove from suggestions" on the same row.
        var kept = all.Where(p => TitleKeys.ItemKeys(entry).Contains(p.StableKey)).ToList();
        db.RetentionPolicies.RemoveRange(kept);
        var related = all
            .Where(p => TitleKeys.PolicyKeys(p).Intersect(keys).Any()).ToList();
        if (related.Count > 1 || TitleKeys.IsAmbiguous(entry))
            throw new InvalidOperationException("Resolve conflicting matches before changing retention.");
        var existing = related.SingleOrDefault();

        if (policy == RetentionPolicyType.Standard && string.IsNullOrWhiteSpace(notes))
        {
            if (existing != null) db.RetentionPolicies.Remove(existing);
            if (existing != null || kept.Count > 0)
            {
                await SaveAsync(db, ct);
                LogRemoved(existing != null ? kept.Append(existing) : kept);
            }
            return;
        }

        var before = existing == null ? "" : Choice(existing);
        if (existing != null)
        {
            existing.Policy = policy;
            existing.KeepUntilDate = policy == RetentionPolicyType.KeepUntilDate ? keepUntilDate : null;
            existing.Notes = notes;
            existing.Title = title;
            existing.MediaType = mediaType;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            db.RetentionPolicies.Add(existing = new RetentionPolicyRecord
            {
                StableKey = stableKey,
                Aliases = string.Join(",", keys.Skip(1)),
                MediaType = mediaType,
                Title = title,
                Policy = policy,
                KeepUntilDate = policy == RetentionPolicyType.KeepUntilDate ? keepUntilDate : null,
                Notes = notes,
                UpdatedAt = DateTime.UtcNow
            });
        }

        await SaveAsync(db, ct);
        LogRemoved(kept);
        LogSet(existing, before);
    }

    public Task<Func<Task>> KeepAsync(IReadOnlyCollection<TitleSummary> rows, string? reason, DateOnly? until = null, CancellationToken ct = default) =>
        SetItemsAsync(rows, until.HasValue ? RetentionPolicyType.KeepUntilDate : RetentionPolicyType.KeepForever,
            string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), until, ct);

    public Task<Func<Task>> SkipNextSeasonsAsync(SonarrSeriesRecord series, string? reason, DateOnly? until = null, CancellationToken ct = default) =>
        KeepAsync([new() { FileName = series.Title, StableKey = TitleKeys.SkipKey(series), IsWholeShow = true }], reason, until, ct);

    public Task<Func<Task>> MarkForDeletionAsync(IReadOnlyCollection<TitleSummary> rows, CancellationToken ct = default) =>
        SetItemsAsync(rows, RetentionPolicyType.Delete, null, null, ct);

    public async Task MarkForDeletionAsync(MatchedMediaEntry entry, CancellationToken ct = default)
    {
        // A protection of the title wins over the mark. For a show it covers the other seasons too, so it is not dropped here.
        var keys = TitleKeys.Identities(entry);
        if ((await GetPoliciesAsync(ct)).Any(p => p.Policy is not (RetentionPolicyType.Delete or RetentionPolicyType.Standard or RetentionPolicyType.Disposable)
            && TitleKeys.PolicyKeys(p).Intersect(keys).Any()))
        {
            if (TitleKeys.IsShowKey(keys[0])) throw new InvalidOperationException("The whole show is kept. Set it to Standard first.");
            await SetPolicyAsync(entry, RetentionPolicyType.Standard, ct: ct);
        }
        await MarkForDeletionAsync([new()
        {
            FileName = entry.FileName, StableKey = ResolveStableKey(entry), IsSeasonGroup = entry.IsSeasonGroup, SeasonNumber = entry.SeasonNumber, IsVersion = entry.IsVersion
        }], ct);
    }

    private async Task<Func<Task>> SetItemsAsync(IReadOnlyCollection<TitleSummary> rows, RetentionPolicyType policy, string? notes, DateOnly? until, CancellationToken ct)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var all = await db.RetentionPolicies.ToListAsync(ct);
        List<(RetentionPolicyRecord Record, string Before)> set = [];
        foreach (var row in rows.DistinctBy(TitleKeys.ItemKey))
        {
            var key = TitleKeys.ItemKey(row);
            var record = all.FirstOrDefault(p => p.StableKey == key)
                // The show can be stored under another of its ids.
                ?? (row.IsWholeShow ? all.FirstOrDefault(p => TitleKeys.PolicyKeys(p).Contains(key)) : null);
            var before = record == null ? "" : Choice(record);
            if (record == null) db.RetentionPolicies.Add(record = new RetentionPolicyRecord { StableKey = key });
            record.MediaType = row.IsWholeShow || TitleKeys.IsShowKey(row.StableKey) ? "series" : TitleKeys.IsMovieKey(row.StableKey) ? "movie" : "file";
            record.Title = row.FileName;
            record.Policy = policy;
            record.KeepUntilDate = until;
            record.Notes = notes;
            record.UpdatedAt = DateTime.UtcNow;
            set.Add((record, before));
        }
        var undo = await SaveAsync(db, ct);
        foreach (var (record, before) in set) LogSet(record, before);
        return undo;
    }

    public Task<Func<Task>> UnmarkAsync(IReadOnlyCollection<TitleSummary> rows, bool onlyThese = false, CancellationToken ct = default) =>
        RemoveAsync(rows, onlyThese, p => p.Policy == RetentionPolicyType.Delete, ct);

    public Task<Func<Task>> UnkeepAsync(IReadOnlyCollection<TitleSummary> rows, bool onlyThese = false, CancellationToken ct = default) =>
        RemoveAsync(rows, onlyThese, p => p.Policy is RetentionPolicyType.KeepForever or RetentionPolicyType.KeepUntilDate or RetentionPolicyType.HighReplayValue, ct);

    private async Task<Func<Task>> RemoveAsync(IReadOnlyCollection<TitleSummary> rows, bool onlyThese, Func<RetentionPolicyRecord, bool> which, CancellationToken ct)
    {
        // The choice can be on the row or on its show.
        var keys = rows.Select(TitleKeys.ItemKey).ToHashSet();
        if (!onlyThese)
            keys.UnionWith(rows.Select(r => r.StableKey).Concat(rows.Where(r => r.IsVersion).Select(r => TitleKeys.ItemKey(r.StableKey, null, r.FileName))));
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var marks = (await db.RetentionPolicies.ToListAsync(ct)).Where(which)
            .Where(p => TitleKeys.PolicyKeys(p).Any(keys.Contains)).ToList();
        if (marks.Count == 0) return () => Task.CompletedTask;
        db.RetentionPolicies.RemoveRange(marks);
        var undo = await SaveAsync(db, ct);
        LogRemoved(marks);
        return undo;
    }

    /// <summary>One choice as it was and as it became. Null where there was none.</summary>
    private sealed record Change(string Key, RetentionPolicyRecord? Before, RetentionPolicyRecord? After);

    private static (RetentionPolicyType, DateOnly?, string?, DateTime)? State(RetentionPolicyRecord? record) =>
        record == null ? null : (record.Policy, record.KeepUntilDate, record.Notes, record.UpdatedAt);

    /// <summary>Takes back these changes, except where something changed again since.</summary>
    private async Task UndoAsync(List<Change> changes)
    {
        if (changes.Count == 0) return;
        using var db = await _dbContextFactory.CreateDbContextAsync();
        // Nobody else can write from here on, so what is compared is still so when it is saved.
        await using var tx = await db.Database.BeginTransactionAsync();
        var now = (await db.RetentionPolicies.ToListAsync()).ToDictionary(p => p.StableKey);
        List<string> skipped = [];
        List<RetentionPolicyRecord> removed = [];
        List<(RetentionPolicyRecord Record, string Before)> restored = [];
        foreach (var (key, old, made) in changes)
        {
            var current = now.GetValueOrDefault(key);
            if (State(current) != State(made))
            {
                skipped.Add((current ?? made ?? old)!.Title);
                continue;
            }
            if (old is not { } record)
            {
                db.RetentionPolicies.Remove(current!);
                removed.Add(current!);
                continue;
            }
            var was = current == null ? "" : Choice(current);
            if (current == null) db.RetentionPolicies.Add(current = new RetentionPolicyRecord { StableKey = key });
            (current.Aliases, current.MediaType, current.Title) = (record.Aliases, record.MediaType, record.Title);
            (current.Policy, current.KeepUntilDate, current.Notes, current.UpdatedAt) = (record.Policy, record.KeepUntilDate, record.Notes, record.UpdatedAt);
            restored.Add((current, was));
        }
        if (removed.Count + restored.Count > 0) await SaveAsync(db, CancellationToken.None);
        await tx.CommitAsync();
        LogRemoved(removed);
        foreach (var (record, was) in restored) LogSet(record, was);
        if (skipped.Count > 0)
            throw new InvalidOperationException($"{(skipped.Count == 1 ? skipped[0] : $"{skipped.Count} titles")} changed again since, so nothing was undone there.");
    }

    public async Task DeletePolicyAsync(string stableKey, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var existing = await db.RetentionPolicies.FirstOrDefaultAsync(p => p.StableKey == stableKey, ct);
        if (existing != null)
        {
            db.RetentionPolicies.Remove(existing);
            await SaveAsync(db, ct);
            LogRemoved([existing]);
        }
    }

    public string ResolveStableKey(MatchedMediaEntry entry) => TitleKeys.Of(entry).First();

    // Persist newly learned identifiers while both systems can still see the same title.
    public async Task RememberAliasesAsync(List<MatchedMediaEntry> entries, CancellationToken ct)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var policies = await db.RetentionPolicies.ToListAsync(ct);
        if (policies.Count == 0) return;
        var byKey = policies.SelectMany(p => TitleKeys.PolicyKeys(p).Select(k => (Key: k, Policy: p)))
            .ToLookup(x => x.Key, x => x.Policy);
        foreach (var entry in entries.Where(e => !TitleKeys.IsAmbiguous(e)))
        {
            var keys = TitleKeys.Identities(entry);
            foreach (var record in keys.SelectMany(k => byKey[k]).Distinct())
                record.Aliases = string.Join(",", TitleKeys.PolicyKeys(record).Concat(keys).Distinct().Where(k => k != record.StableKey));
        }
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
    }

    public string ResolveMediaType(MatchedMediaEntry entry)
    {
        if (entry.SonarrSeries != null || entry.SonarrEpisode != null || entry.PlexEpisode != null || entry.IsSeasonGroup)
            return "series";

        if (entry.RadarrMovie != null || entry.PlexMovie != null)
            return "movie";

        return "file";
    }

    private static string ResolveDisplayTitle(MatchedMediaEntry entry)
    {
        var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
        if (series != null && !string.IsNullOrWhiteSpace(series.Title))
            return series.Title;
        if (entry.RadarrMovie != null && !string.IsNullOrWhiteSpace(entry.RadarrMovie.Title))
            return entry.RadarrMovie.Title;
        if (entry.PlexMovie != null && !string.IsNullOrWhiteSpace(entry.PlexMovie.Title))
            return entry.PlexMovie.Title;
        return entry.FileName;
    }
}
