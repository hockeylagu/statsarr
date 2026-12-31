using System.Collections.Concurrent;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>One sync of a source at a time. Two together would add the same new titles twice, so the second one waits.</summary>
public static class SyncTurn
{
    /// <summary>Both the Plex and the Tautulli sync change the stored plays.</summary>
    public const string Plays = "plays";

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

    /// <summary>The turn when nothing syncs now, otherwise null.</summary>
    public static IDisposable? TryTake(string source)
    {
        var turn = Turns.GetOrAdd(source, _ => new(1, 1));
        return turn.Wait(0) ? new Held(turn) : null;
    }

    private sealed class Held(SemaphoreSlim turn) : IDisposable
    {
        public void Dispose() => turn.Release();
    }
}
