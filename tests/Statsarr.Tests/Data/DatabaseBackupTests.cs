using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Statsarr.Data;
using Statsarr.Infrastructure;
using Xunit;

namespace Statsarr.Tests.Data;

public sealed class DatabaseBackupTests : IDisposable
{
    private const string OldMigration = "20260516190328_CascadeDeleteHistory";
    private readonly string _folder = Directory.CreateTempSubdirectory("statsarr-backup-").FullName;

    private AppDbContext Open(string? file = null) => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite($"Data Source={file ?? Path.Combine(_folder, "statsarr.db")};Pooling=False").Options);

    [Fact]
    public async Task OldDatabase_IsCopiedWithRecentChangesBeforeTheUpdate()
    {
        await using var db = Open();
        await db.GetService<IMigrator>().MigrateAsync(OldMigration);
        // Kept open, so the change below is still in the -wal file when the copy is made.
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await db.Database.ExecuteSqlRawAsync("UPDATE AppConfigs SET PlexUrl = 'http://example.test' WHERE Id = 1;");

        var backup = DatabaseBackup.BeforeMigration(db);
        await db.Database.MigrateAsync();

        Assert.NotNull(backup);
        await using var copy = Open(backup);
        Assert.Equal(OldMigration, (await copy.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal("http://example.test", await copy.Database.SqlQueryRaw<string>("SELECT PlexUrl AS Value FROM AppConfigs WHERE Id = 1").SingleAsync());
        Assert.Null(DatabaseBackup.BeforeMigration(db));
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "backups")));
    }

    [Fact]
    public async Task NewDatabase_IsNotCopied()
    {
        await using var db = Open();
        Assert.Null(DatabaseBackup.BeforeMigration(db));
        Assert.False(Directory.Exists(Path.Combine(_folder, "backups")));
    }

    [Fact]
    public async Task OnlyTheFiveNewestCopiesAreKept()
    {
        var backups = Directory.CreateDirectory(Path.Combine(_folder, "backups")).FullName;
        for (int i = 1; i <= 6; i++) await File.WriteAllTextAsync(Path.Combine(backups, $"statsarr_2020010{i}_000000_000_Old.db"), "");
        await File.WriteAllTextAsync(Path.Combine(backups, "mine.db"), "");
        await using var db = Open();
        await db.GetService<IMigrator>().MigrateAsync(OldMigration);

        var backup = DatabaseBackup.BeforeMigration(db);

        var left = Directory.GetFiles(backups).Select(Path.GetFileName).ToList();
        Assert.Equal(6, left.Count);
        Assert.Contains("mine.db", left);
        Assert.Contains(Path.GetFileName(backup), left);
        Assert.DoesNotContain("statsarr_20200102_000000_000_Old.db", left);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, true);
    }
}
