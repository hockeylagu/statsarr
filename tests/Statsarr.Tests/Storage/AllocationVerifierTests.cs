using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

public class AllocationVerifierTests
{
    private static MatchedMediaEntry Movie(string path = "a", long size = 100) => new()
    {
        FileName = path,
        Status = MatchStatus.PlexOnly,
        PlexMovie = new PlexMovieRecord { PlexKey = path, AddedAt = DateTime.UtcNow.AddYears(-3) },
        PlexFile = new PlexMovieFileRecord { FilePath = path, Size = size }
    };

    [Fact]
    public void AllocationRequiresAllLinksAndUniqueOwner()
    {
        var a = Movie("a");
        var b = Movie("b");

        AllocationVerifier.Assign([a], _ => new("disk:1", 100, 4096, 2));
        Assert.Null(a.VerifiedBytes);

        AllocationVerifier.Assign([a, b], _ => new("disk:1", 100, 4096, 1));
        Assert.Null(b.VerifiedBytes);

        var group = new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [a, b] };
        AllocationVerifier.Assign([group], _ => new("disk:1", 100, 4096, 2));
        Assert.Equal(4096L, group.VerifiedBytes);

        group.DeletionScore = 59;
        Assert.Equal(0, DashboardFilter.Savings([group]));

        group.DeletionScore = 60;
        Assert.Equal(4096, DashboardFilter.Savings([group]));
    }

    [Fact]
    public void PlatformAllocationReadsRealFile()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;

        var path = typeof(AllocationVerifierTests).Assembly.Location;
        var allocation = AllocationVerifier.Inspect(path);

        Assert.NotNull(allocation);
        Assert.Equal(new FileInfo(path).Length, allocation.Size);
        Assert.True(allocation.Links > 0);
    }

    [Fact]
    public async Task VerifyAsync_OnlyInspectsScannedFiles_AndSkipsWhenScannerNeverRan()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;

        var realPath = typeof(AllocationVerifierTests).Assembly.Location;
        var realSize = new FileInfo(realPath).Length;

        using var factory = TestDbContextFactory.CreateInMemory();
        var verifier = new AllocationVerifier(factory);

        // 1. Scanner has not run yet -> nothing verified
        var unverifiedEntry = Movie(realPath, realSize);
        await verifier.VerifyAsync([unverifiedEntry], CancellationToken.None);
        Assert.Null(unverifiedEntry.VerifiedBytes);

        // 2. Scanner ran, but path is NOT in FileRecords -> must not inspect arbitrary remote path
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig
            {
                Id = 1,
                RootScanFolder = Path.GetDirectoryName(realPath)!,
                FileScannerLastSync = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await verifier.VerifyAsync([unverifiedEntry], CancellationToken.None);
        Assert.Null(unverifiedEntry.VerifiedBytes);

        // 3. Path IS in FileRecords -> verified bytes populated
        using (var db = factory.CreateDbContext())
        {
            db.FileRecords.Add(new FileRecord { FilePath = realPath, Size = realSize });
            await db.SaveChangesAsync();
        }

        await verifier.VerifyAsync([unverifiedEntry], CancellationToken.None);
        Assert.NotNull(unverifiedEntry.VerifiedBytes);
        Assert.True(unverifiedEntry.VerifiedBytes > 0);
    }
}
