using Statsarr.Models;

namespace Statsarr.Services;

public interface IMediaMatchingService
{
    Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default);
}
