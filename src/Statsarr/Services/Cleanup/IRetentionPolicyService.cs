using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>
/// The choices of people. Each call changes all of its rows, or none when it fails, and most return what takes it back. That throws an
/// <see cref="InvalidOperationException"/> with a message for people when a title was changed again since, and leaves that one as it is.
/// </summary>
public interface IRetentionPolicyService
{
    Task<List<RetentionPolicyRecord>> GetPoliciesAsync(CancellationToken ct = default);
    Task SetPolicyAsync(MatchedMediaEntry entry, RetentionPolicyType policy, DateOnly? keepUntilDate = null, string? notes = null, CancellationToken ct = default);
    /// <summary>Keeps rows (a movie, a show, a season, an episode or a download) out of the cleanup suggestions.</summary>
    Task<Func<Task>> KeepAsync(IReadOnlyCollection<TitleSummary> rows, string? reason, DateOnly? until = null, CancellationToken ct = default);
    /// <summary>Leaves a show out of the advice on its next seasons. It can still be suggested for deletion.</summary>
    Task<Func<Task>> SkipNextSeasonsAsync(SonarrSeriesRecord series, string? reason, DateOnly? until = null, CancellationToken ct = default);
    /// <summary>Marks rows for deletion. Deletes nothing.</summary>
    Task<Func<Task>> MarkForDeletionAsync(IReadOnlyCollection<TitleSummary> rows, CancellationToken ct = default);
    Task MarkForDeletionAsync(MatchedMediaEntry entry, CancellationToken ct = default);
    /// <param name="onlyThese">Leaves a mark on the whole title as it is.</param>
    Task<Func<Task>> UnmarkAsync(IReadOnlyCollection<TitleSummary> rows, bool onlyThese = false, CancellationToken ct = default);
    /// <summary>Stops keeping these rows, and the title they belong to when it is kept as a whole.</summary>
    /// <param name="onlyThese">Keeps the title as a whole, and only releases what was kept for these rows alone.</param>
    Task<Func<Task>> UnkeepAsync(IReadOnlyCollection<TitleSummary> rows, bool onlyThese = false, CancellationToken ct = default);
    Task DeletePolicyAsync(string stableKey, CancellationToken ct = default);
    Task RememberAliasesAsync(List<MatchedMediaEntry> entries, CancellationToken ct);
    string ResolveStableKey(MatchedMediaEntry entry);
    string ResolveMediaType(MatchedMediaEntry entry);
}
