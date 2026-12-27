using Statsarr.Models;

namespace Statsarr.Services;

public interface IDeletionRuleService
{
    Task PopulateDeletionPrioritiesAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default);

    Task PopulateDeletionPrioritiesAsync(List<MatchedMediaEntry> entries, bool verifyAllocation, CancellationToken ct = default) =>
        PopulateDeletionPrioritiesAsync(entries, ct);
}
