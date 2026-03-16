using Microsoft.EntityFrameworkCore;

namespace Statsarr.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<AppConfig> AppConfigs { get; set; }
    public DbSet<QbittorrentInstance> QbittorrentInstances { get; set; }
    public DbSet<ScanResult> ScanResults { get; set; }
    public DbSet<TorrentRecord> TorrentRecords { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<AppConfig>().HasData(new AppConfig { Id = 1 });
    }
}
