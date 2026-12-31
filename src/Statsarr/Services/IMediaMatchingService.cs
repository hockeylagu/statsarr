using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IMediaMatchingService
{
    Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default);
    /// <summary>The title with this key, and those that can share a torrent with it.</summary>
    Task<List<MatchedMediaEntry>> GetGroupAsync(string stableKey, CancellationToken ct = default);
    Task<List<TitleSummary>> GetMatchSummaryAsync(CancellationToken ct = default);
    /// <summary>Finds out again what belongs together, also when nothing changed.</summary>
    Task RebuildMatchesAsync(CancellationToken ct = default);
    /// <summary>Calculates what is out of date, and returns whether something was.</summary>
    Task<bool> UpdateMatchesAsync(CancellationToken ct = default);
}
