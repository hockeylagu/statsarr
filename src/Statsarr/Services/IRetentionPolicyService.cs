using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IRetentionPolicyService
{
    Task<List<RetentionPolicyRecord>> GetPoliciesAsync(CancellationToken ct = default);
    Task SetPolicyAsync(MatchedMediaEntry entry, RetentionPolicyType policy, DateOnly? keepUntilDate = null, string? notes = null, CancellationToken ct = default);
    /// <summary>Keeps one row (a movie, a show, a season, an episode or a download) out of the cleanup suggestions. Returns the key that undoes it.</summary>
    Task<string> KeepAsync(MatchedMediaRecord row, string? reason, DateOnly? until = null, CancellationToken ct = default);
    /// <summary>Leaves a show out of the advice on its next seasons. It can still be suggested for deletion. Returns the key that undoes it.</summary>
    Task<string> SkipNextSeasonsAsync(SonarrSeriesRecord series, string? reason, DateOnly? until = null, CancellationToken ct = default);
    /// <summary>Marks one row for deletion. Deletes nothing. Returns the key that undoes it.</summary>
    Task<string> MarkForDeletionAsync(MatchedMediaRecord row, CancellationToken ct = default);
    Task<string> MarkForDeletionAsync(MatchedMediaEntry entry, CancellationToken ct = default);
    /// <param name="onlyThese">Leaves a mark on the whole title as it is.</param>
    Task UnmarkAsync(IReadOnlyCollection<MatchedMediaRecord> rows, bool onlyThese = false, CancellationToken ct = default);
    /// <summary>Stops keeping these rows, and the title they belong to when it is kept as a whole.</summary>
    /// <param name="onlyThese">Keeps the title as a whole, and only releases what was kept for these rows alone.</param>
    Task UnkeepAsync(IReadOnlyCollection<MatchedMediaRecord> rows, bool onlyThese = false, CancellationToken ct = default);
    /// <summary>
    /// Makes all the choices in <paramref name="change"/>, or none when one fails. Returns what takes them back. That throws an
    /// <see cref="InvalidOperationException"/> with a message for people when a title was changed again since, and leaves that one as it is.
    /// </summary>
    Task<Func<Task>> ChangeTogetherAsync(Func<Task> change);
    Task DeletePolicyAsync(string stableKey, CancellationToken ct = default);
    Task RememberAliasesAsync(List<MatchedMediaEntry> entries, CancellationToken ct);
    string ResolveStableKey(MatchedMediaEntry entry);
    string ResolveMediaType(MatchedMediaEntry entry);
}
