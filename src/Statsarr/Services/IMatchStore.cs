using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IMatchStore
{
    void MarkStale();
    Task MarkStaleAsync(CancellationToken ct = default);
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
    public static IDisposable MarkStaleWhenDone(this IMatchStore? store) => new Scope(store);

    private sealed class Scope(IMatchStore? store) : IDisposable
    {
        public void Dispose() => store?.MarkStale();
    }
}
