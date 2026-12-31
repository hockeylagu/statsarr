using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IMediaMatchingService
{
    Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default);
    /// <summary>The titles with their links and what is marked or kept now, for deleting. Doesn't wait for new scores, which can be out of date here.</summary>
    Task<List<MatchedMediaEntry>> GetLinkedMediaAsync(CancellationToken ct = default);
    Task<List<MatchedMediaRecord>> GetMatchSummaryAsync(CancellationToken ct = default);
    Task RebuildMatchesAsync(CancellationToken ct = default);
    /// <summary>Calculates the matches again only when they are out of date, and returns whether they were.</summary>
    Task<bool> UpdateMatchesAsync(CancellationToken ct = default);
}
