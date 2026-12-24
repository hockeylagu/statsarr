using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

public class StorageVolumeServiceTests
{
    [Fact]
    public void ForecastRequiresContinuousFreshSameCapacityAndIndependentVolumes()
    {
        var rows = Enumerable.Range(0, 30).Select(i => new StorageSnapshotRecord
        {
            Source = "A",
            VolumePath = "/",
            CapturedAt = DateTime.UtcNow.Date.AddDays(-i),
            TotalBytes = 2000,
            FreeBytes = 720 + i * 12
        }).ToList();

        Assert.Equal(60, StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);

        rows.Add(new StorageSnapshotRecord { Source = "B", VolumePath = "/", TotalBytes = 2000, FreeBytes = 720 });
        Assert.Equal(2, StorageVolumeService.BuildVolumeSummaries(rows).Count);
        rows.RemoveAt(30);

        rows[20].TotalBytes++;
        Assert.Null(StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);
        rows[20].TotalBytes--;

        foreach (var row in rows) row.CapturedAt = row.CapturedAt.AddDays(-4);
        Assert.Null(StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);

        rows[0].CapturedAt = DateTime.UtcNow;
        Assert.Null(StorageVolumeService.BuildVolumeSummaries(rows).Single().EstimatedDaysRemaining);
    }

    [Fact]
    public async Task CaptureDailySnapshotsAsync_UpsertsSameDayReadingInsteadOfDuplicating()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "k" });
            await db.SaveChangesAsync();
        }

        long freeBytes = 500_000;
        var radarrClient = new Mock<IRadarrClient>();
        radarrClient.Setup(c => c.GetDiskSpaceAsync("http://radarr", "k", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [new DiskSpaceResource { Path = "/media", Label = "Media", TotalSpace = 1_000_000, FreeSpace = freeBytes }]);

        var service = new StorageVolumeService(
            factory,
            radarrClient.Object,
            Mock.Of<ISonarrClient>(),
            NullLogger<StorageVolumeService>.Instance);

        await service.CaptureDailySnapshotsAsync();
        freeBytes = 400_000;
        await service.CaptureDailySnapshotsAsync();

        using var verifyDb = factory.CreateDbContext();
        var radarrSnapshots = await verifyDb.StorageSnapshots
            .Where(s => s.Source == "Radarr #1" && s.VolumePath == "/media")
            .ToListAsync();

        var snapshot = Assert.Single(radarrSnapshots);
        Assert.Equal(400_000, snapshot.FreeBytes);
    }

    [Fact]
    public async Task CaptureDailySnapshotsAsync_PersistsHealthySourcesBeforeThrowingOnPartialFailure()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "k" });
            db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "k" });
            await db.SaveChangesAsync();
        }

        var radarrClient = new Mock<IRadarrClient>();
        radarrClient.Setup(c => c.GetDiskSpaceAsync("http://radarr", "k", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new DiskSpaceResource { Path = "/movies", Label = "Movies", TotalSpace = 2_000_000, FreeSpace = 1_000_000 }]);

        var sonarrClient = new Mock<ISonarrClient>();
        sonarrClient.Setup(c => c.GetDiskSpaceAsync("http://sonarr", "k", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Sonarr unreachable"));

        var service = new StorageVolumeService(
            factory,
            radarrClient.Object,
            sonarrClient.Object,
            NullLogger<StorageVolumeService>.Instance);

        await Assert.ThrowsAsync<IOException>(() => service.CaptureDailySnapshotsAsync());

        using var verifyDb = factory.CreateDbContext();
        var saved = await verifyDb.StorageSnapshots
            .Where(s => s.Source == "Radarr #1" && s.VolumePath == "/movies")
            .SingleOrDefaultAsync();
        Assert.NotNull(saved);
        Assert.Equal(1_000_000, saved.FreeBytes);
    }
}
