using Microsoft.EntityFrameworkCore;

namespace Statsarr.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Services.QuickSync.Current?.Look(ChangeTracker);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public DbSet<AppConfig> AppConfigs { get; set; }
    public DbSet<QbittorrentInstance> QbittorrentInstances { get; set; }
    public DbSet<FileRecord> FileRecords { get; set; }
    public DbSet<TorrentRecord> TorrentRecords { get; set; }
    public DbSet<PlexLibraryRecord> PlexLibraryRecords { get; set; }
    public DbSet<PlexMovieRecord> PlexMovieRecords { get; set; }
    public DbSet<PlexShowRecord> PlexShowRecords { get; set; }
    public DbSet<PlexEpisodeRecord> PlexEpisodeRecords { get; set; }
    public DbSet<PlexMovieFileRecord> PlexMovieFileRecords { get; set; }
    public DbSet<PlexEpisodeFileRecord> PlexEpisodeFileRecords { get; set; }
    public DbSet<TorrentFileRecord> TorrentFileRecords { get; set; }
    public DbSet<DirectoryRecord> DirectoryRecords { get; set; }
    public DbSet<RadarrInstance> RadarrInstances { get; set; }
    public DbSet<RadarrMovieRecord> RadarrMovieRecords { get; set; }
    public DbSet<RadarrHistoryRecord> RadarrHistoryRecords { get; set; }
    public DbSet<SonarrInstance> SonarrInstances { get; set; }
    public DbSet<SonarrSeriesRecord> SonarrSeriesRecords { get; set; }
    public DbSet<SonarrEpisodeRecord> SonarrEpisodeRecords { get; set; }
    public DbSet<SonarrHistoryRecord> SonarrHistoryRecords { get; set; }
    public DbSet<TautulliHistoryRecord> TautulliHistoryRecords { get; set; }
    public DbSet<SeerRequestRecord> SeerRequestRecords { get; set; } = null!;
    public DbSet<UserMapping> UserMappings { get; set; }
    public DbSet<ManualMatch> ManualMatches { get; set; }
    public DbSet<RetentionPolicyRecord> RetentionPolicies { get; set; }
    public DbSet<CleanupRecord> CleanupRecords { get; set; }
    public DbSet<RemovedTitleRecord> RemovedTitles { get; set; }
    public DbSet<StorageSnapshotRecord> StorageSnapshots { get; set; }
    public DbSet<TitleRecord> Titles { get; set; }
    public DbSet<TitleFileRecord> TitleFiles { get; set; }
    public DbSet<TitleKeyRecord> TitleKeys { get; set; }
    public DbSet<TitleScoreRecord> TitleScores { get; set; }
    public DbSet<NextSeasonRecord> NextSeasons { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<AppConfig>().HasData(new AppConfig { Id = 1 });

        modelBuilder.Entity<TorrentFileRecord>()
            .HasOne(f => f.TorrentRecord)
            .WithMany(t => t.Files)
            .HasForeignKey(f => f.TorrentRecordId);

        modelBuilder.Entity<SonarrEpisodeRecord>()
            .HasOne(e => e.Series)
            .WithMany(s => s.EpisodeRecords)
            .HasForeignKey(e => e.SonarrSeriesRecordId);

        modelBuilder.Entity<SonarrHistoryRecord>()
            .HasOne(h => h.EpisodeRecord)
            .WithMany(e => e.HistoryRecords)
            .HasForeignKey(h => h.SonarrEpisodeRecordId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<RadarrHistoryRecord>()
            .HasOne(h => h.RadarrMovieRecord)
            .WithMany(m => m.HistoryRecords)
            .HasForeignKey(h => h.RadarrMovieRecordId)
            .OnDelete(DeleteBehavior.Cascade);

        // High-traffic lookup and join indexes. The unique ones keep a title from being stored twice.
        modelBuilder.Entity<TautulliHistoryRecord>(entity =>
        {
            entity.HasIndex(h => h.TautulliRowId);
            entity.HasIndex(h => h.PlexKey);
            entity.HasIndex(h => h.WatchedAt);
            entity.HasIndex(h => h.User);
        });

        modelBuilder.Entity<TorrentRecord>(entity =>
        {
            entity.HasIndex(t => t.Hash);
            entity.HasIndex(t => new { t.QbittorrentInstanceId, t.Hash }).IsUnique();
        });

        modelBuilder.Entity<TorrentFileRecord>()
            .HasIndex(f => f.TorrentHash);

        modelBuilder.Entity<FileRecord>()
            .HasIndex(f => f.FilePath);

        modelBuilder.Entity<DirectoryRecord>()
            .HasIndex(d => d.FullPath);

        modelBuilder.Entity<PlexMovieRecord>(entity =>
        {
            entity.HasIndex(m => m.PlexKey).IsUnique();
            entity.HasIndex(m => m.LibraryKey);
            entity.HasIndex(m => m.TmdbId);
        });

        modelBuilder.Entity<PlexShowRecord>(entity =>
        {
            entity.HasIndex(s => s.PlexKey).IsUnique();
            entity.HasIndex(s => s.LibraryKey);
            entity.HasIndex(s => s.TvdbId);
        });

        modelBuilder.Entity<PlexEpisodeRecord>(entity =>
        {
            entity.HasIndex(e => e.PlexKey).IsUnique();
            entity.HasIndex(e => e.ShowPlexKey);
            entity.HasIndex(e => e.LibraryKey);
        });

        modelBuilder.Entity<RadarrMovieRecord>(entity =>
        {
            entity.HasIndex(m => new { m.RadarrInstanceId, m.RadarrMovieId }).IsUnique();
            entity.HasIndex(m => m.TmdbId);
        });

        modelBuilder.Entity<RadarrHistoryRecord>(entity =>
        {
            entity.HasIndex(h => new { h.RadarrInstanceId, h.RadarrHistoryId }).IsUnique();
            entity.HasIndex(h => h.MovieId);
            entity.HasIndex(h => h.Date);
            entity.HasIndex(h => h.DownloadId);
        });

        modelBuilder.Entity<SonarrSeriesRecord>(entity =>
        {
            entity.HasIndex(s => new { s.SonarrInstanceId, s.SonarrSeriesId }).IsUnique();
            entity.HasIndex(s => s.TvdbId);
        });

        modelBuilder.Entity<SonarrEpisodeRecord>(entity =>
        {
            entity.HasIndex(e => e.SonarrEpisodeId);
            entity.HasIndex(e => new { e.SonarrSeriesRecordId, e.SonarrEpisodeId }).IsUnique();
            entity.HasIndex(e => e.SeriesId);
        });

        modelBuilder.Entity<SonarrHistoryRecord>(entity =>
        {
            entity.HasIndex(h => new { h.SonarrInstanceId, h.SonarrHistoryId }).IsUnique();
            entity.HasIndex(h => h.EpisodeId);
            entity.HasIndex(h => h.Date);
            entity.HasIndex(h => h.DownloadId);
        });

        modelBuilder.Entity<SeerRequestRecord>(entity =>
        {
            entity.HasIndex(r => r.ExternalId);
            entity.HasIndex(r => r.TmdbId);
            entity.HasIndex(r => r.TvdbId);
        });

        modelBuilder.Entity<ManualMatch>()
            .HasIndex(m => m.FileName)
            .IsUnique();

        modelBuilder.Entity<UserMapping>()
            .HasIndex(u => u.SeerUsername)
            .IsUnique();

        modelBuilder.Entity<RetentionPolicyRecord>()
            .HasIndex(r => r.StableKey)
            .IsUnique();

        modelBuilder.Entity<StorageSnapshotRecord>()
            .HasIndex(s => new { s.VolumePath, s.CapturedAt });

        modelBuilder.Entity<RemovedTitleRecord>().HasIndex(r => r.RemovedAt);

        modelBuilder.Entity<TitleRecord>(entity =>
        {
            entity.HasOne(t => t.Score).WithOne().HasForeignKey<TitleScoreRecord>(s => s.TitleId);
            entity.HasMany(t => t.Files).WithOne().HasForeignKey(f => f.TitleId);
            entity.HasOne<NextSeasonRecord>().WithOne().HasForeignKey<NextSeasonRecord>(n => n.TitleId);
        });
        // The keys of a choice are compared without regard to case.
        modelBuilder.Entity<TitleKeyRecord>().Property(k => k.Key).UseCollation("NOCASE");
    }
}
