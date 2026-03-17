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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<AppConfig>().HasData(new AppConfig { Id = 1 });

        modelBuilder.Entity<TorrentFileRecord>()
            .HasOne(f => f.TorrentRecord)
            .WithMany(t => t.Files)
            .HasForeignKey(f => f.TorrentRecordId);
    }
}
