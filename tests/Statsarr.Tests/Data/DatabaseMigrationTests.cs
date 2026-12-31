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

    [Fact]
    public async Task NewTablesForTheTitlesLeaveEverythingElseAsItWas()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync("20261231030930_AddRecycledAt");
        var columns = new Dictionary<string, List<string>>();
        await Read("SELECT m.name, c.name, c.type FROM sqlite_master m, pragma_table_info(m.name) c WHERE m.type = 'table' AND m.name NOT LIKE '\\_\\_%' ESCAPE '\\' AND m.name <> 'sqlite_sequence' ORDER BY 1, c.cid",
            r => { if (!columns.TryGetValue(r.GetString(0), out var list)) columns[r.GetString(0)] = list = []; list.Add($"{r.GetString(1)}|{r.GetString(2)}"); });
        // A row in every table, with a value in every column.
        await Execute("PRAGMA foreign_keys = OFF; DELETE FROM AppConfigs;");
        foreach (var (table, list) in columns)
            await Execute($"INSERT INTO \"{table}\" ({string.Join(", ", list.Select(c => $"\"{c.Split('|')[0]}\""))}) VALUES ({string.Join(", ", list.Select((c, i) => c.EndsWith("TEXT") ? $"'2026-01-{i % 28 + 1:00}'" : $"{i + 1}"))})");
        columns.Remove("MatchedMediaRecords");
        // Whether the titles are up to date is what has to change.
        columns["AppConfigs"].RemoveAll(c => c.StartsWith("Matches"));
        // The setting for the name of a folder is gone.
        foreach (var table in new[] { "RadarrInstances", "SonarrInstances" }) columns[table].RemoveAll(c => c.StartsWith("LocalPath") || c.StartsWith("RemotePath"));
        var before = await Values();
        Assert.True(before.Count > 20);

        await db.Database.MigrateAsync();

        Assert.Equal(before, await Values());
        await Read("SELECT MatchesStale, MatchesComputedAtUtc FROM AppConfigs", r => Assert.Equal((1, true), (r.GetInt32(0), r.IsDBNull(1))));

        async Task Execute(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
        async Task Read(string sql, Action<SqliteDataReader> row)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) row(reader);
        }
        async Task<List<string>> Values()
        {
            List<string> values = [];
            foreach (var (table, list) in columns)
                await Read($"SELECT {string.Join(", ", list.Select(c => $"\"{c.Split('|')[0]}\""))} FROM \"{table}\"", r => values.Add($"{table}: {string.Join(", ", Enumerable.Range(0, r.FieldCount).Select(r.GetValue))}"));
            return values;
        }
    }
}
