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
    public async Task WithoutServices_OnlyTheDiskOfTheRootFolderIsShown()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        var service = new StorageVolumeService(factory, Mock.Of<IRadarrClient>(), Mock.Of<ISonarrClient>(),
            NullLogger<StorageVolumeService>.Instance);

        // No root folder yet: the only disks here are the container's own.
        Assert.Empty(await service.CaptureDailySnapshotsAsync());
        Assert.Empty(await service.GetVolumesAsync());

        var root = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        using (var db = factory.CreateDbContext())
        {
            // Stored by an earlier version before the root folder was set.
            db.StorageSnapshots.Add(new StorageSnapshotRecord
            {
                Source = "LocalDrive", VolumePath = "/old", Label = "/old", TotalBytes = 1000, FreeBytes = 500, CapturedAt = DateTime.UtcNow
            });
            var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1);
            if (config == null) db.AppConfigs.Add(config = new AppConfig { Id = 1 });
            config.RootScanFolder = root;
            await db.SaveChangesAsync();
        }

        var expected = OperatingSystem.IsWindows() ? Path.GetPathRoot(root) : root;
        Assert.Equal(expected, Assert.Single(await service.GetVolumesAsync()).VolumePath);
        var captured = Assert.Single(await service.CaptureDailySnapshotsAsync());
        Assert.Equal(expected, captured.VolumePath);
        Assert.True(captured.TotalBytes > 0);
        Assert.Equal(expected, Assert.Single(await service.GetVolumesAsync()).VolumePath);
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

    private const long TiB = 1L << 40;

    private static VolumeSpaceInfo Volume(string source, string path, long total, long free, DateTime? at = null) =>
        new(path, path, total, free, source, at ?? DateTime.UtcNow);

    [Fact]
    public void GroupDisks_JoinsSameMountsAcrossServicesAndPaths()
    {
        var now = DateTime.UtcNow;
        string[] sources = ["Radarr #1", "Radarr #2", "Radarr #3", "Sonarr #1", "Sonarr #2"];
        var volumes = sources.SelectMany(s => new[]
        {
            Volume(s, "/", TiB, TiB / 2, now), Volume(s, "/config", TiB, TiB / 2, now), Volume(s, "/data", 40 * TiB, 10 * TiB, now)
        });

        var disks = StorageVolumeService.GroupDisks(volumes);

        Assert.Equal([5, 10], disks.Select(d => d.Mounts.Count));
        Assert.Equal(["/data", "/"], disks.Select(d => d.Volume.VolumePath));
    }

    [Fact]
    public void GroupDisks_JoinsTheAppsOwnContainerMountUnderAnotherPath()
    {
        var now = DateTime.UtcNow;
        var disk = Assert.Single(StorageVolumeService.GroupDisks([
            Volume("Radarr #1", "/data", 40 * TiB, 10 * TiB, now),
            Volume("LocalDrive", "/mnt/user/data", 40 * TiB, 10 * TiB - 4096, now)
        ]));
        Assert.Equal(2, disk.Mounts.Count);
    }

    [Fact]
    public void GroupDisks_KeepsFreshReadingWhenOneServiceIsBehind()
    {
        var disk = Assert.Single(StorageVolumeService.GroupDisks([
            Volume("Sonarr #1", "/data", 40 * TiB, 15 * TiB, DateTime.UtcNow.AddDays(-9)),
            Volume("Radarr #1", "/data", 40 * TiB, 10 * TiB)
        ]));
        Assert.False(disk.Volume.IsStale);
        Assert.Equal(10 * TiB, disk.Volume.FreeBytes);
    }

    [Fact]
    public void GroupDisks_SeparatesDifferentFreeSpaceOrCapacity()
    {
        Assert.Equal(3, StorageVolumeService.GroupDisks([
            Volume("A", "/one", 40 * TiB, 10 * TiB),
            Volume("A", "/two", 40 * TiB, 12 * TiB),
            Volume("A", "/three", 20 * TiB, 10 * TiB)
        ]).Count);
    }

    [Fact]
    public void FindMediaDisk_UsesLongestMountAndOnlyItsFiles()
    {
        var disks = StorageVolumeService.GroupDisks([
            Volume("A", "/", 90 * TiB, TiB), Volume("A", "/data", 40 * TiB, 10 * TiB)
        ]);
        var result = StorageVolumeService.FindMediaDisk(disks,
            [new("/data/movies/a.mkv", 9, true), new("/data/tv/b.mkv", 9, false), new("/database/c.mkv", 5, true)]);

        Assert.Equal("/data", result!.Value.Disk.Volume.VolumePath);
        Assert.Equal(2, result.Value.Files.Count);
        Assert.Null(StorageVolumeService.FindMediaDisk([], []));
    }

    [Fact]
    public void FindMediaDisk_FallsBackToLargestDiskWhenNoMountMatches()
    {
        var disks = StorageVolumeService.GroupDisks([Volume("A", "/x", TiB, 1), Volume("A", "/y", 2 * TiB, 1)]);
        var result = StorageVolumeService.FindMediaDisk(disks, [new(@"\\server\share\a.mkv", 9, true)]);
        Assert.Equal("/y", result!.Value.Disk.Volume.VolumePath);
        Assert.Single(result.Value.Files);
    }

    [Fact]
    public void StorageBreakdown_AddsUpAndFlagsImpossibleTotals()
    {
        var split = StorageBreakdown.Create(total: 100, free: 20, movies: 30, shows: 25, unlinked: 5);
        Assert.Equal(20, split.Other);
        Assert.Equal(100, split.Movies + split.Shows + split.Unlinked + split.Other + split.Free);
        Assert.False(split.ExceedsUsed);

        var impossible = StorageBreakdown.Create(100, 20, 60, 30, null);
        Assert.Equal(0, impossible.Other);
        Assert.True(impossible.ExceedsUsed);
    }
}
