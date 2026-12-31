using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IMatchStore
{
    void MarkStale();
    Task MarkStaleAsync(CancellationToken ct = default);
    /// <summary>A mark or keep changed. The scores have to be calculated again, but which files and torrents belong to a title stays as it is.</summary>
    Task MarkChoicesStaleAsync(CancellationToken ct = default) => MarkStaleAsync(ct);
    /// <summary>Whether nothing but marks and keeps changed since the matches were calculated.</summary>
    Task<bool> AreLinksFreshAsync(CancellationToken ct = default) => Task.FromResult(false);
    Task<bool> IsFreshAsync(string stateKey, CancellationToken ct = default);
    /// <summary>What <see cref="SaveAsync"/> needs to know whether something changed since the matches were started.</summary>
    Task<long> GetRevisionAsync(CancellationToken ct = default);
    Task SaveAsync(List<MatchedMediaEntry> entries, string stateKey, long revision, CancellationToken ct = default);
    Task<List<MatchedMediaRecord>> LoadTopLevelAsync(CancellationToken ct = default);
    Task<List<MatchedMediaEntry>> LoadHydratedAsync(CancellationToken ct = default);
}

public static class MatchStoreExtensions
{
    /// <summary>Marks materialized matches stale when the returned scope ends, even after a partial failure.</summary>
    /// <remarks>A quick sync that found nothing new leaves them as they are.</remarks>
    public static IDisposable MarkStaleWhenDone(this IMatchStore? store) => new Scope(store, QuickSync.Current);

    private sealed class Scope(IMatchStore? store, QuickSync? quick) : IDisposable
    {
        public void Dispose()
        {
            if (quick is not { Changed: false }) store?.MarkStale();
        }
    }
}
