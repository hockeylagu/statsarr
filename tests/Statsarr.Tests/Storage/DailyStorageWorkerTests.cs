using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Storage;

public class DailyStorageWorkerTests
{
    [Fact]
    public async Task ExecuteAsync_CapturesDailySnapshotOnStartupAndStopsOnCancel()
    {
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Mock<IStorageVolumeService>();
        storage.Setup(s => s.CaptureDailySnapshotsAsync(It.IsAny<CancellationToken>()))
            .Callback(() => captured.TrySetResult())
            .ReturnsAsync([]);

        using var provider = new ServiceCollection()
            .AddScoped(_ => storage.Object)
            .BuildServiceProvider();

        var worker = new DailyStorageWorker(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<DailyStorageWorker>.Instance);
        using var cts = new CancellationTokenSource();

        await worker.StartAsync(cts.Token);
        await captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await worker.StopAsync(CancellationToken.None);

        storage.Verify(s => s.CaptureDailySnapshotsAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_SwallowsTransientErrorsWithoutCrashing()
    {
        var attempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Mock<IStorageVolumeService>();
        storage.Setup(s => s.CaptureDailySnapshotsAsync(It.IsAny<CancellationToken>()))
            .Callback(() => attempted.TrySetResult())
            .ThrowsAsync(new HttpRequestException("Arr offline"));

        using var provider = new ServiceCollection()
            .AddScoped(_ => storage.Object)
            .BuildServiceProvider();

        var worker = new DailyStorageWorker(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<DailyStorageWorker>.Instance);
        using var cts = new CancellationTokenSource();

        await worker.StartAsync(cts.Token);
        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await worker.StopAsync(CancellationToken.None);

        storage.Verify(s => s.CaptureDailySnapshotsAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
