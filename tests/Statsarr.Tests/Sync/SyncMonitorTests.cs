using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Sync;

public class SyncMonitorTests
{
    private readonly SyncMonitor _monitor = new(NullLogger<SyncMonitor>.Instance);

    [Fact]
    public async Task ShowsTheProgressUntilTheRunEnds()
    {
        var release = new TaskCompletionSource();
        var reported = new TaskCompletionSource();
        var changes = new List<bool>();
        _monitor.RunsChanged += _ => throw new InvalidOperationException("A page that fails");
        _monitor.RunsChanged += r => changes.Add(r.IsRunning);

        var work = _monitor.RunAsync("Sync all", null, async run =>
        {
            run.Report(new SyncProgress { Operation = "Scanning files...", Current = 5, Total = 10 });
            run.Report(new SyncProgress { Operation = "Plex sync", IsCompleted = true });
            // A scan inside a sync belongs to it.
            await _monitor.RunAsync("File scan", run, _ => Task.FromResult<SyncProgress?>(null));
            reported.SetResult();
            await release.Task;
            return null;
        });

        await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var running = Assert.Single(_monitor.Running);
        Assert.Equal(5, running.Progress.Current);
        release.SetResult();
        await work;

        Assert.False(_monitor.IsRunning);
        Assert.True(running.Progress.IsCompleted);
        running.Report(new SyncProgress { Operation = "Late" });
        Assert.Equal("Sync all finished", running.Progress.Operation);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public async Task KeepsTheReasonOfAFailure()
    {
        SyncRun? last = null;
        _monitor.RunsChanged += r => last = r;
        await Assert.ThrowsAsync<IOException>(() => _monitor.RunAsync("File scan", null, _ => throw new IOException("offline")));

        Assert.False(_monitor.IsRunning);
        Assert.Equal(("File scan failed", "offline", true), (last!.Progress.Operation, last.Progress.Detail, last.Progress.IsFailed));
    }
}
