using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Sync;

public class SynchronizationServiceTests
{
    [Fact]
    public async Task SyncAllAsync_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var service = new SynchronizationService(
            Mock.Of<IPlexService>(),
            Mock.Of<IRadarrService>(),
            Mock.Of<ISonarrService>(),
            Mock.Of<IQbittorrentService>(),
            Mock.Of<ITautulliService>(),
            Mock.Of<ISeerService>(),
            NullLogger<SynchronizationService>.Instance);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.SyncAllAsync(false, null, cts.Token));
    }

    [Fact]
    public async Task SyncAllAsync_RunsOneAtATime()
    {
        int running = 0, most = 0;
        var plex = new Mock<IPlexService>();
        plex.Setup(s => s.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                most = Math.Max(most, Interlocked.Increment(ref running));
                await Task.Delay(50);
                Interlocked.Decrement(ref running);
            });
        // Each page and the schedule have their own instance.
        SynchronizationService Create() => new(plex.Object, Mock.Of<IRadarrService>(), Mock.Of<ISonarrService>(), Mock.Of<IQbittorrentService>(),
            Mock.Of<ITautulliService>(), Mock.Of<ISeerService>(), NullLogger<SynchronizationService>.Instance);

        await Task.WhenAll(Create().SyncAllAsync(), Create().SyncAllAsync());

        Assert.Equal(1, most);
        plex.Verify(s => s.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SyncAllAsync_ReturnsPartialFailureResult_WhenOneServiceThrows()
    {
        var plexMock = new Mock<IPlexService>();
        var radarrMock = new Mock<IRadarrService>();
        var sonarrMock = new Mock<ISonarrService>();
        var qbitMock = new Mock<IQbittorrentService>();
        var tautulliMock = new Mock<ITautulliService>();
        var seerMock = new Mock<ISeerService>();

        plexMock.Setup(s => s.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        radarrMock.Setup(s => s.SyncAllInstancesAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Radarr 500"));
        sonarrMock.Setup(s => s.SyncAllInstancesAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        qbitMock.Setup(s => s.SyncAllInstancesAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        tautulliMock.Setup(s => s.SyncHistoryAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        seerMock.Setup(s => s.SyncRequestsAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new SynchronizationService(
            plexMock.Object,
            radarrMock.Object,
            sonarrMock.Object,
            qbitMock.Object,
            tautulliMock.Object,
            seerMock.Object,
            NullLogger<SynchronizationService>.Instance);

        var result = await service.SyncAllAsync();

        Assert.False(result.AllSucceeded);
        Assert.True(result.AnyFailed);
        Assert.Equal(6, result.Services.Count);

        var failed = Assert.Single(result.FailedServices);
        Assert.Equal("Radarr", failed.ServiceName);
        Assert.Contains("Radarr 500", failed.ErrorMessage);
        Assert.Equal(5, result.Services.Count(s => s.Success));
    }
}
