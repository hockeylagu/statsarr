using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IDeletionRuleService
{
    Task PopulateDeletionPrioritiesAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default);

    Task PopulateDeletionPrioritiesAsync(List<MatchedMediaEntry> entries, bool verifyAllocation, CancellationToken ct = default) =>
        PopulateDeletionPrioritiesAsync(entries, ct);

    /// <summary>Sets what is marked or kept, by hand or by a tag, and leaves the scores.</summary>
    void ApplyChoices(List<MatchedMediaEntry> entries, IReadOnlyCollection<RetentionPolicyRecord> policies);
}
