using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Tests.TestSupport;

internal sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>, IDisposable
{
    private static readonly Lazy<SqliteConnection> Empty = new(() =>
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        return connection;
    });

    private readonly DbContextOptions<AppDbContext> _options;
    private readonly SqliteConnection? _sqliteConnection;

    private TestDbContextFactory(DbContextOptions<AppDbContext> options, SqliteConnection? sqliteConnection = null)
    {
        _options = options;
        _sqliteConnection = sqliteConnection;
    }

    public static TestDbContextFactory CreateInMemory(string? databaseName = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName ?? Guid.NewGuid().ToString())
            .Options;

        return new TestDbContextFactory(options);
    }

    public static TestDbContextFactory CreateSqlite()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        // Copying the empty tables is much faster than making them for each test.
        lock (Empty.Value) Empty.Value.BackupDatabase(connection);

        return new TestDbContextFactory(options, connection);
    }

    /// <summary>For code that uses the database from several threads. Each context has its own connection, as in the app.</summary>
    public static TestDbContextFactory CreateSqliteFile(string path)
    {
        var source = $"DataSource={path};Pooling=False";
        using var connection = new SqliteConnection(source);
        connection.Open();
        lock (Empty.Value) Empty.Value.BackupDatabase(connection);
        return new TestDbContextFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(source).Options);
    }

    public AppDbContext CreateDbContext() => new(_options);

    public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new AppDbContext(_options));

    public void Dispose()
    {
        _sqliteConnection?.Close();
        _sqliteConnection?.Dispose();
    }
}
