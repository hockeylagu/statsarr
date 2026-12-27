using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Infrastructure;

/// <summary>Copies the database before an update changes its structure, so the previous version can be restored.</summary>
public static class DatabaseBackup
{
    private const int Kept = 5;

    /// <summary>Returns the path of the copy, or null when the database is new or already up to date.</summary>
    public static string? BeforeMigration(AppDbContext db)
    {
        var file = new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
        if (!File.Exists(file)) return null;
        var applied = db.Database.GetAppliedMigrations().LastOrDefault();
        if (applied == null || !db.Database.GetPendingMigrations().Any()) return null;

        var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, "backups")).FullName;
        var backup = Path.Combine(folder, $"statsarr_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{applied}.db");
        // A half-written copy must never look like a good one.
        var partial = backup + ".partial";
        // SQLite's own copy includes changes still waiting in the -wal file.
        using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = partial, Pooling = false }.ToString()))
        {
            target.Open();
            db.Database.OpenConnection();
            try { ((SqliteConnection)db.Database.GetDbConnection()).BackupDatabase(target); }
            finally { db.Database.CloseConnection(); }
        }
        File.Move(partial, backup);

        foreach (var old in Directory.GetFiles(folder, "statsarr_*.db").OrderDescending(StringComparer.Ordinal).Skip(Kept))
            File.Delete(old);
        return backup;
    }
}
