using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

public sealed class FileScannerServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "statsarr-scan-" + Guid.NewGuid().ToString("N"));

    public FileScannerServiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static (FileScannerService Service, TestDbContextFactory Factory, ServiceProvider Provider) CreateService()
    {
        var factory = TestDbContextFactory.CreateSqlite();
        var services = new ServiceCollection();
        services.AddScoped(_ => factory.CreateDbContext());
        var provider = services.BuildServiceProvider();
        var scanner = new FileScannerService(
            NullLogger<FileScannerService>.Instance,
            provider.GetRequiredService<IServiceScopeFactory>());

        return (scanner, factory, provider);
    }

    [Fact]
    public async Task ScanDirectoryAsync_UpsertsRecursiveFilesAndRemovesDeletedOnes()
    {
        var (scanner, factory, provider) = CreateService();
        using var _ = factory;
        using var __ = provider;

        var subDir = Path.Combine(_tempRoot, "Movies", "Dune (2021)");
        Directory.CreateDirectory(subDir);
        var file1 = Path.Combine(subDir, "Dune.mkv");
        var file2 = Path.Combine(subDir, "Extra.mkv");
        await File.WriteAllTextAsync(file1, "initial-content");
        await File.WriteAllTextAsync(file2, "to-be-deleted");

        // First scan: both files and directory hierarchy are recorded
        await scanner.ScanDirectoryAsync(_tempRoot);

        using (var db = factory.CreateDbContext())
        {
            var files = await db.FileRecords.OrderBy(f => f.FilePath).ToListAsync();
            Assert.Equal(2, files.Count);
            Assert.Contains(files, f => f.FilePath == file1 && f.Size == new FileInfo(file1).Length);
            Assert.Contains(files, f => f.FilePath == file2);
            Assert.NotEmpty(await db.DirectoryRecords.ToListAsync());
        }

        // Modify file1 and delete file2
        await File.WriteAllTextAsync(file1, "updated-longer-content");
        File.Delete(file2);

        // Second scan: file1 size updated, file2 removed from DB
        await scanner.ScanDirectoryAsync(_tempRoot);

        using (var db = factory.CreateDbContext())
        {
            var remaining = await db.FileRecords.ToListAsync();
            var only = Assert.Single(remaining);
            Assert.Equal(file1, only.FilePath);
            Assert.Equal(new FileInfo(file1).Length, only.Size);
        }
    }

    [Fact]
    public async Task ScanFromConfigAsync_ScansConfiguredRootAndUpdatesLastSync()
    {
        var (scanner, factory, provider) = CreateService();
        using var _ = factory;
        using var __ = provider;

        var sampleFile = Path.Combine(_tempRoot, "sample.mkv");
        await File.WriteAllTextAsync(sampleFile, "data");

        using (var db = factory.CreateDbContext())
        {
            var config = await db.AppConfigs.SingleAsync();
            config.RootScanFolder = _tempRoot;
            config.FileScannerLastSync = null;
            await db.SaveChangesAsync();
        }

        await scanner.ScanFromConfigAsync();

        using (var db = factory.CreateDbContext())
        {
            var config = await db.AppConfigs.SingleAsync();
            Assert.NotNull(config.FileScannerLastSync);
            var scanned = Assert.Single(await db.FileRecords.ToListAsync());
            Assert.Equal(sampleFile, scanned.FilePath);
        }
    }
}
