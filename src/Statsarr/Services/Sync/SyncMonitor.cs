using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>What is syncing or scanning now, whoever started it, so any page can show it.</summary>
public sealed class SyncMonitor(ILogger<SyncMonitor> logger)
{
    private readonly Lock _lock = new();
    private readonly List<SyncRun> _running = [];

    /// <summary>A run made progress.</summary>
    public event Action<SyncRun>? Progressed;
    /// <summary>A run started or finished.</summary>
    public event Action<SyncRun>? RunsChanged;

    public IReadOnlyList<SyncRun> Running { get { lock (_lock) return [.. _running]; } }
    /// <summary>Quick syncs don't count: nobody has to wait for them.</summary>
    public bool IsRunning { get { lock (_lock) return _running.Any(r => !r.IsBackground); } }

    /// <summary>Shows <paramref name="work"/> until it ends. Work that is part of another run reports to that one.</summary>
    public async Task RunAsync(string name, IProgress<SyncProgress>? progress, Func<SyncRun, Task<SyncProgress?>> work, bool background = false)
    {
        if (progress is SyncRun parent)
        {
            await work(parent);
            return;
        }

        var run = new SyncRun($"Starting {name.ToLowerInvariant()}...", progress, r => Notify(Progressed, r)) { IsBackground = background };
        lock (_lock) _running.Add(run);
        Notify(RunsChanged, run);
        SyncProgress? result = null;
        try
        {
            // SQLite reads block, which would freeze the page that started it.
            result = await Task.Run(() => work(run)) ?? new SyncProgress { Operation = $"{name} finished", IsCompleted = true };
        }
        catch (Exception ex)
        {
            result = new SyncProgress { Operation = $"{name} failed", Detail = ex.Message, IsFailed = true };
            throw;
        }
        finally
        {
            run.Finish(result!);
            lock (_lock) _running.Remove(run);
            Notify(RunsChanged, run);
        }
    }

    // A page that fails to draw must not stop the sync.
    private void Notify(Action<SyncRun>? handlers, SyncRun run)
    {
        foreach (var handler in handlers?.GetInvocationList().Cast<Action<SyncRun>>() ?? [])
        {
            try { handler(run); }
            catch (Exception ex) { logger.LogWarning(ex, "A page could not show the sync progress"); }
        }
    }
}

public sealed class SyncRun(string operation, IProgress<SyncProgress>? also, Action<SyncRun> progressed) : IProgress<SyncProgress>
{
    private readonly Lock _lock = new();

    public SyncProgress Progress { get; private set; } = new() { Operation = operation };
    public bool IsRunning { get; private set; } = true;
    /// <summary>A quick sync that no one asked for, so it isn't shown as one that runs.</summary>
    public bool IsBackground { get; init; }
    public bool HasChanges { get; set; } = true;

    public void Report(SyncProgress value)
    {
        // One service being done does not end the run, and a late report must not hide the result.
        if (value.IsCompleted || value.IsFailed) return;
        lock (_lock)
        {
            if (!IsRunning) return;
            Progress = value;
        }
        also?.Report(value);
        progressed(this);
    }

    internal void Finish(SyncProgress result)
    {
        lock (_lock) (Progress, IsRunning) = (result, false);
        also?.Report(result);
    }
}
