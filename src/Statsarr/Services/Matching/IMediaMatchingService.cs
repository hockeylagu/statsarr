using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IMediaMatchingService
{
    Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default);
    /// <summary>The titles with these keys, and those that can share a torrent with them.</summary>
    Task<List<MatchedMediaEntry>> GetGroupsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default);
    /// <summary>The titles with these keys as they were calculated last, to show next to a list that is there already.</summary>
    Task<List<MatchedMediaEntry>> LoadTitlesAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default);
    /// <summary>Every title, without its files.</summary>
    Task<List<LibraryTitle>> GetLibraryAsync(CancellationToken ct = default);
    Task<List<TitleSummary>> GetMatchSummaryAsync(CancellationToken ct = default);
    /// <summary>Finds out again what belongs together, also when nothing changed.</summary>
    Task RebuildMatchesAsync(CancellationToken ct = default);
    /// <summary>Calculates what is out of date, and returns whether something was.</summary>
    Task<bool> UpdateMatchesAsync(CancellationToken ct = default);
}
