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
            service.SyncAllAsync(ct: cts.Token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SyncAllAsync_ScansFilesFirstOnlyWhenAsked(bool scanFiles, bool scanFails)
    {
        var calls = new List<string>();
        var scanner = new Mock<IFileScannerService>();
        scanner.Setup(s => s.ScanFromConfigAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(() => { calls.Add("files"); return scanFails ? Task.FromException(new IOException("offline")) : Task.CompletedTask; });
        var plex = new Mock<IPlexService>();
        plex.Setup(s => s.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(() => { calls.Add("plex"); return Task.CompletedTask; });
        var service = new SynchronizationService(plex.Object, Mock.Of<IRadarrService>(), Mock.Of<ISonarrService>(), Mock.Of<IQbittorrentService>(),
            Mock.Of<ITautulliService>(), Mock.Of<ISeerService>(), NullLogger<SynchronizationService>.Instance, fileScanner: scanner.Object);

        var result = await service.SyncAllAsync(scanFiles: scanFiles);

        Assert.Equal(scanFiles ? ["files", "plex"] : ["plex"], calls);
        Assert.Equal(scanFails ? ["Files"] : [], result.FailedServices.Select(s => s.ServiceName));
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
            .ThrowsAsync(new HttpRequestException("x", null, System.Net.HttpStatusCode.InternalServerError));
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
        Assert.Contains("error 500", failed.ErrorMessage);
        Assert.Equal(5, result.Services.Count(s => s.Success));
    }

    [Fact]
    public async Task SyncAllAsync_ReadsPlaysAndRequestsAfterTheLibrary()
    {
        var calls = new List<string>();
        var plex = new Mock<IPlexService>();
        plex.Setup(s => s.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(async () => { await Task.Delay(50); lock (calls) calls.Add("plex"); });
        var tautulli = new Mock<ITautulliService>();
        tautulli.Setup(s => s.SyncHistoryAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(() => { lock (calls) calls.Add("tautulli"); return Task.CompletedTask; });
        var service = new SynchronizationService(plex.Object, Mock.Of<IRadarrService>(), Mock.Of<ISonarrService>(), Mock.Of<IQbittorrentService>(),
            tautulli.Object, Mock.Of<ISeerService>(), NullLogger<SynchronizationService>.Instance);

        await service.SyncAllAsync();

        Assert.Equal(["plex", "tautulli"], calls);
    }

    [Fact]
    public async Task AFailedServiceIsNotLoggedAgainAsAnError()
    {
        var radarr = new Mock<IRadarrService>();
        radarr.Setup(s => s.SyncAllInstancesAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("radarr-4k: refused"));
        var log = new TestSupport.LogLines<SynchronizationService>();
        await new SynchronizationService(Mock.Of<IPlexService>(), radarr.Object, Mock.Of<ISonarrService>(), Mock.Of<IQbittorrentService>(),
            Mock.Of<ITautulliService>(), Mock.Of<ISeerService>(), log).SyncAllAsync();
        Assert.Contains("Radarr: radarr-4k: refused", Assert.Single(log, l => l.Contains("refused")));
    }
}
