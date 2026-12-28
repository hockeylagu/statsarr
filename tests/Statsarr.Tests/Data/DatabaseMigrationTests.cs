using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Statsarr.Data;
using Xunit;

namespace Statsarr.Tests.Data;

public class DatabaseMigrationTests
{
    [Fact]
    public async Task StartupMigrations_UpgradeExistingDatabaseAndMatchCurrentModel()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);

        Assert.False(db.Database.HasPendingModelChanges());
        await db.GetService<IMigrator>().MigrateAsync("20260516190328_CascadeDeleteHistory");
        await db.Database.ExecuteSqlRawAsync("UPDATE AppConfigs SET PlexUrl = 'http://example.test' WHERE Id = 1;");

        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal("http://example.test", (await db.AppConfigs.SingleAsync()).PlexUrl);
    }

    [Fact]
    public async Task TitlesStoredTwiceDoNotStopTheUpgrade()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync("20261228005502_AddWatchProgress");
        for (var i = 0; i < 2; i++)
            await db.Database.ExecuteSqlRawAsync("INSERT INTO PlexMovieRecords (PlexKey, Title, LibraryKey, LastUpdated, AddedAt) VALUES ('7', 'Dune', '1', '2026-01-01', '2026-01-01');");

        await db.Database.MigrateAsync();

        Assert.Equal("7", (await db.PlexMovieRecords.SingleAsync()).PlexKey);
    }
}
