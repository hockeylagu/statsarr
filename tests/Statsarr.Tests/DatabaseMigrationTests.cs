using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Statsarr.Data;
using Xunit;

namespace Statsarr.Tests;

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
        var config = await db.AppConfigs.SingleAsync();
        config.PlexUrl = "http://example.test";
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal("http://example.test", (await db.AppConfigs.SingleAsync()).PlexUrl);
    }
}
