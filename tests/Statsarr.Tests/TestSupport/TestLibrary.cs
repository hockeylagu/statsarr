using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.TestSupport;

/// <summary>
/// A small library in a real database, with every way in which titles depend on each other: seasons of a show, versions of a movie,
/// a torrent shared by titles, a leftover download of a title that is there, and episodes that are only listed because they are monitored.
/// </summary>
internal sealed class TestLibrary : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    public TestDbContextFactory Factory { get; }
    public SqliteMatchStore Store { get; }
    public RetentionPolicyService Policies { get; }
    public UserMappingService Users { get; }
    public CleanupHistory Cleanups { get; }
    public Mock<IServiceHealthService> Health { get; } = new();
    public MediaMatchingService Matching { get; private set; }

    public TestLibrary()
    {
        Factory = TestDbContextFactory.CreateSqliteFile(_file);
        Fill();
        Store = new(Factory);
        Policies = new(Factory, Store);
        Users = new(Factory, NullLogger<UserMappingService>.Instance, Store);
        Cleanups = new(Factory);
        SetHealth(SourceHealthState.Healthy);
        Matching = Restart();
    }

    public void Dispose()
    {
        Factory.Dispose();
        File.Delete(_file);
    }

    public void SetHealth(SourceHealthState tautulli) => Health.Setup(h => h.GetHealthSummaryAsync(It.IsAny<CancellationToken>()))
        .ReturnsAsync(new ServiceHealthSummary([new("Tautulli", "tautulli", tautulli, null, null, null)], 1, 1, false, null));

    /// <summary>The service as after a start of the app: it knows nothing but the database.</summary>
    public MediaMatchingService Restart() => Matching = new(
        new PlexService(Mock.Of<IPlexClient>(), Factory, NullLogger<PlexService>.Instance),
        new QbittorrentService(Mock.Of<IQbittorrentClient>(), Factory, NullLogger<QbittorrentService>.Instance),
        new RadarrService(Mock.Of<IRadarrClient>(), Factory, NullLogger<RadarrService>.Instance),
        new SonarrService(Mock.Of<ISonarrClient>(), Factory, NullLogger<SonarrService>.Instance),
        new TautulliService(Mock.Of<ITautulliClient>(), Factory, NullLogger<TautulliService>.Instance),
        new SeerService(Mock.Of<ISeerClient>(), Factory, NullLogger<SeerService>.Instance),
        new DeletionRuleService(Users, NullLogger<DeletionRuleService>.Instance, retentionPolicyService: Policies, health: Health.Object, verifier: new AllocationVerifier(Factory)),
        new ManualMatchService(Factory, NullLogger<ManualMatchService>.Instance, Store),
        NullLogger<MediaMatchingService>.Instance, Store, Health.Object, Policies, new AllocationVerifier(Factory), Cleanups);

    // In the middle of a day, so no age changes to another number of days during a test.
    private static DateTime Ago(int days) => DateTime.UtcNow.AddDays(-days).AddHours(-12);

    private void Fill()
    {
        using var db = Factory.CreateDbContext();
        var config = db.AppConfigs.FirstOrDefault(c => c.Id == 1) ?? db.AppConfigs.Add(new AppConfig { Id = 1 }).Entity;
        (config.RootScanFolder, config.FileScannerLastSync, config.HistoryImported) = ("/data", DateTime.UtcNow, true);
        db.RadarrInstances.Add(new() { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
        db.SonarrInstances.Add(new() { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
        db.QbittorrentInstances.Add(new() { Id = 1, Name = "qBittorrent", Url = "http://qbit" });

        long size = 20_000_000_000;
        int file = 0;
        void Scan(string path, long bytes, params string[] links)
        {
            var id = $"file{++file}";
            foreach (var link in links.Prepend(path))
                db.FileRecords.Add(new() { FilePath = link, Size = bytes, Allocated = bytes, Identity = id, HardlinkCount = links.Length + 1 });
        }
        void Torrent(string hash, string name, string state, params (string Name, long Size)[] files)
        {
            db.TorrentRecords.Add(new() { Hash = hash, Name = name, State = state, SavePath = "/data/torrents", ContentPath = "", Category = "", Tags = "", QbittorrentInstanceId = 1, Size = files.Sum(f => f.Size), AddedOn = new DateTimeOffset(Ago(900)).ToUnixTimeSeconds(), CompletionOn = 1,
                Files = [.. files.Select(f => new TorrentFileRecord { TorrentHash = hash, Name = f.Name, Size = f.Size })] });
        }
        void Movie(string title, int tmdb, string name, long bytes, int added, string plexKey, bool inRadarr = true, params string[] links)
        {
            db.PlexMovieRecords.Add(new() { PlexKey = plexKey, Title = title, Year = 2000 + tmdb, TmdbId = tmdb, LibraryKey = "1", AddedAt = Ago(added), MediaFiles = [new() { FilePath = $"/data/movies/{title}/{name}", Size = bytes }] });
            Scan($"/data/movies/{title}/{name}", bytes, links);
            if (inRadarr) db.RadarrMovieRecords.Add(new() { RadarrInstanceId = 1, RadarrMovieId = tmdb, Title = title, Year = 2000 + tmdb, TmdbId = tmdb, Monitored = tmdb % 2 == 0, Path = $"/data/movies/{title}", FilePath = $"/data/movies/{title}/{name}", FileId = tmdb });
        }

        Movie("Alone", 1, "Alone.2001.mkv", ++size, 1000, "m1");
        // Two files of one movie, as two items in Plex.
        Movie("Twice", 2, "Twice.2002.1080p.mkv", ++size, 900, "m2");
        Movie("Twice", 2, "Twice.2002.2160p.mkv", ++size, 700, "m3", inRadarr: false);
        // Two movies in one stopped torrent.
        var (left, right) = (++size, ++size);
        Movie("Left", 3, "Left.2003.mkv", left, 1200, "m4", true, "/data/torrents/Pack/Left.2003.mkv");
        Movie("Right", 4, "Right.2004.mkv", right, 1100, "m5", true, "/data/torrents/Pack/Right.2004.mkv");
        Torrent("pack", "Pack", "stoppedUP", ("Pack/Left.2003.mkv", left), ("Pack/Right.2004.mkv", right));
        Movie("Seeding", 5, "Seeding.2005.mkv", ++size, 1300, "m6", true, "/data/torrents/Seeding.2005.mkv");
        Torrent("seeding", "Seeding.2005", "stalledUP", ("Seeding.2005.mkv", size));
        // Another version of a movie that is there, and a download of one that is not.
        Torrent("leftover", "Alone.2001.720p", "stoppedUP", ("Alone.2001.720p.mkv", ++size));
        Scan("/data/torrents/Alone.2001.720p.mkv", size);
        Torrent("unknown", "Nowhere.1999", "stoppedUP", ("Nowhere.1999.mkv", ++size));
        Scan("/data/torrents/Nowhere.1999.mkv", size);

        void Show(string title, int tvdb, bool inSonarr, bool continuing, int seasons, bool missing, bool monitored = true)
        {
            var show = $"s{tvdb}";
            db.PlexShowRecords.Add(new() { PlexKey = show, Title = title, TvdbId = tvdb, LibraryKey = "2" });
            var series = !inSonarr ? null : db.SonarrSeriesRecords.Add(new() { SonarrInstanceId = 1, SonarrSeriesId = tvdb, TvdbId = tvdb, Title = title, Path = $"/data/tv/{title}", Monitored = continuing && monitored, Status = continuing ? "continuing" : "ended" }).Entity;
            db.SaveChanges();
            for (int season = 1; season <= seasons + (missing ? 1 : 0); season++)
            {
                List<(string, long)> files = [];
                for (int episode = 1; episode <= 2; episode++)
                {
                    var name = $"{title}.S{season:00}E{episode:00}.mkv";
                    var there = season <= seasons;
                    if (series != null) db.SonarrEpisodeRecords.Add(new() { SonarrSeriesRecordId = series.Id, SonarrEpisodeId = tvdb * 100 + season * 10 + episode, SeasonNumber = season, EpisodeNumber = episode, Title = $"E{episode}", Monitored = continuing && monitored, FilePath = there ? $"/data/tv/{title}/{name}" : null });
                    if (!there) continue;
                    db.PlexEpisodeRecords.Add(new() { PlexKey = $"{show}e{season}{episode}", ShowPlexKey = show, Title = $"E{episode}", SeasonNumber = season, EpisodeNumber = episode, AddedAt = Ago(1000 - season * 10), MediaFiles = [new() { FilePath = $"/data/tv/{title}/{name}", Size = ++size }] });
                    Scan($"/data/tv/{title}/{name}", size, $"/data/torrents/{title}/{name}");
                    files.Add(($"{title}/{name}", size));
                }
                // The first two seasons come from one torrent.
                if (season == 2) _first.AddRange(files);
                if (season == 1) _first = files;
                if (season > 2 && season <= seasons) Torrent($"{show}-{season}", $"{title}.S{season:00}", "stoppedUP", [.. files]);
            }
            Torrent($"{show}-1", title, "stoppedUP", [.. _first]);
        }
        Show("Ended", 11, inSonarr: true, continuing: false, seasons: 3, missing: false);
        Show("Running", 12, inSonarr: true, continuing: true, seasons: 2, missing: true);
        Show("Plexonly", 13, inSonarr: false, continuing: false, seasons: 2, missing: false);
        // Someone finished it, and more is to come that nobody downloads.
        Show("Followed", 14, inSonarr: true, continuing: true, seasons: 1, missing: false, monitored: false);

        void Play(string key, string user, int days, int percent) =>
            db.TautulliHistoryRecords.Add(new() { TautulliRowId = days, PlexKey = key, User = user, WatchedAt = Ago(days), PercentComplete = percent, Duration = 100 });
        Play("m1", "ann", 1500, 95);
        Play("m2", "ann", 400, 95);
        Play("m4", "bob", 300, 40);
        Play("s11e11", "ann", 800, 95);
        Play("s12e11", "bob", 700, 95);
        Play("s14e11", "ann", 210, 95);
        Play("s14e12", "ann", 209, 95);
        db.SeerRequestRecords.Add(new() { ExternalId = 1, Title = "Right", MediaType = "movie", TmdbId = 4, Status = 5, RequestedByUsername = "carl", CreatedAt = Ago(1100) });
        db.SaveChanges();
    }

    private List<(string, long)> _first = [];
}
