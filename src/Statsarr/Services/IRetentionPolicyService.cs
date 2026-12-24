using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IRetentionPolicyService
{
    Task<List<RetentionPolicyRecord>> GetPoliciesAsync(CancellationToken ct = default);
    Task SetPolicyAsync(MatchedMediaEntry entry, RetentionPolicyType policy, DateOnly? keepUntilDate = null, string? notes = null, CancellationToken ct = default);
    Task DeletePolicyAsync(string stableKey, CancellationToken ct = default);
    Task RememberAliasesAsync(List<MatchedMediaEntry> entries, CancellationToken ct);
    string ResolveStableKey(MatchedMediaEntry entry);
    string ResolveMediaType(MatchedMediaEntry entry);
}
