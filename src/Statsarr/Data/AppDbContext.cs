using Microsoft.EntityFrameworkCore;

namespace Statsarr.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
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
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<RadarrHistoryRecord>()
            .HasOne(h => h.RadarrMovieRecord)
            .WithMany(m => m.HistoryRecords)
            .HasForeignKey(h => h.RadarrMovieRecordId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
