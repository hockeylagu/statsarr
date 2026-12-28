using System.Collections.Concurrent;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>One sync of a source at a time. Two together would add the same new titles twice, so the second one waits.</summary>
internal static class SyncTurn
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Turns = new();

    /// <summary>Waits for the sync that runs now, if any. Dispose the result to let the next one start.</summary>
    public static async Task<IDisposable> TakeAsync(string source, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var turn = Turns.GetOrAdd(source, _ => new(1, 1));
        if (!turn.Wait(0, ct))
        {
            progress?.Report(new SyncProgress { Operation = "Waiting for the sync that is running..." });
            await turn.WaitAsync(ct);
        }
        return new Held(turn);
    }

    private sealed class Held(SemaphoreSlim turn) : IDisposable
    {
        public void Dispose() => turn.Release();
    }
}
