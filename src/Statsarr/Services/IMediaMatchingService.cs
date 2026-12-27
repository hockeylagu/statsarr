using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IMediaMatchingService
{
    Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default);
    Task<List<MatchedMediaRecord>> GetMatchSummaryAsync(CancellationToken ct = default);
    Task RebuildMatchesAsync(CancellationToken ct = default);
}
