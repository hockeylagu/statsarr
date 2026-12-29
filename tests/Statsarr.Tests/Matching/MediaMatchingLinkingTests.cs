using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Matching;

public class MediaMatchingLinkingTests
{
    private (MediaMatchingService Service, AppDbContext Db, Mock<IManualMatchService> ManualMatchService) CreateService()
    {
        string dbName = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        var db = new AppDbContext(options);

        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => new AppDbContext(options));
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => new AppDbContext(options));

        var plexService = new PlexService(new Mock<IPlexClient>().Object, dbFactory.Object, new Mock<ILogger<PlexService>>().Object);
        var qbitService = new QbittorrentService(new Mock<IQbittorrentClient>().Object, dbFactory.Object, new Mock<ILogger<QbittorrentService>>().Object);
        var radarrService = new RadarrService(new Mock<IRadarrClient>().Object, dbFactory.Object, new Mock<ILogger<RadarrService>>().Object);
        var sonarrService = new SonarrService(new Mock<ISonarrClient>().Object, dbFactory.Object, new Mock<ILogger<SonarrService>>().Object);
        var tautulliService = new TautulliService(new Mock<ITautulliClient>().Object, dbFactory.Object, new Mock<ILogger<TautulliService>>().Object);
        var seerService = new SeerService(new Mock<ISeerClient>().Object, dbFactory.Object, new Mock<ILogger<SeerService>>().Object);

        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
        db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
        db.SaveChanges();

        var mappingService = new Mock<IUserMappingService>();
        mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());

        var manualMatchService = new Mock<IManualMatchService>();
        manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<ManualMatch>());

        var deletionRuleService = new DeletionRuleService(mappingService.Object, new Mock<ILogger<DeletionRuleService>>().Object);

        var service = new MediaMatchingService(
            plexService, qbitService, radarrService, sonarrService,
            tautulliService, seerService, deletionRuleService,
            manualMatchService.Object, new Mock<ILogger<MediaMatchingService>>().Object);

        return (service, db, manualMatchService);
    }

    [Fact]
    public async Task RadarrMovieFileRenamed_ChainsHistoryBridgeToPlexAndQbit()
    {
        var (service, db, _) = CreateService();

        var movie = new RadarrMovieRecord { Id = 1, RadarrMovieId = 10, RadarrInstanceId = 1, Title = "Dune", Year = 2021, Path = "/movies/Dune (2021)" };
        db.RadarrMovieRecords.Add(movie);
        db.RadarrHistoryRecords.AddRange(
            new RadarrHistoryRecord
            {
                RadarrInstanceId = 1,
                RadarrMovieRecordId = 1,
                MovieId = 10,
                EventType = "downloadFolderImported",
                SourcePath = "/torrents/Dune.2021.1080p.mkv",
                ImportedPath = "/movies/Dune (2021)/Dune.2021.1080p.mkv",
                Date = DateTime.UtcNow.AddDays(-10)
            },
            new RadarrHistoryRecord
            {
                RadarrInstanceId = 1,
                RadarrMovieRecordId = 1,
                MovieId = 10,
                EventType = "movieFileRenamed",
                SourcePath = "/movies/Dune (2021)/Dune.2021.1080p.mkv",
                ImportedPath = "/movies/Dune (2021)/Dune (2021) [1080p].mkv",
                Date = DateTime.UtcNow.AddDays(-5)
            });

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "p1",
            Title = "Dune",
            Year = 2021,
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "/movies/Dune (2021)/Dune (2021) [1080p].mkv", Size = 5L * 1024 * 1024 * 1024 } }
        });

        db.TorrentRecords.Add(new TorrentRecord { Hash = "h1", Name = "Dune.2021.1080p.mkv", State = "uploading" });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "h1", Name = "Dune.2021.1080p.mkv", Size = 5L * 1024 * 1024 * 1024 });
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        var entry = Assert.Single(results);
        Assert.Equal(MatchStatus.AllThreeRadarr, entry.Status);
        Assert.Equal("Dune (2021) [1080p].mkv", entry.FileName);
        Assert.Contains(entry.MatchReasons, r => r.Method == MatchMethod.HistoryBridge);
    }

    [Fact]
    public async Task FolderPathFallback_LinksLocalizedPlexMovieWithoutHistory()
    {
        var (service, db, _) = CreateService();

        db.RadarrMovieRecords.Add(new RadarrMovieRecord
        {
            Id = 1,
            RadarrMovieId = 42,
            RadarrInstanceId = 1,
            Title = "Encanto",
            Year = 2021,
            TmdbId = 568124,
            Path = "/data/media/movies-french/Encanto (2021) {imdb-tt2953050}"
        });

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "p-encanto",
            Title = "Encanto, la fantastique famille Madrigal",
            Year = 2021,
            MediaFiles = new List<PlexMovieFileRecord>
            {
                new() { FilePath = "/data/movies-french/Encanto (2021) {imdb-tt2953050}/Encanto.2021.MULTi.VFF.2160p.mkv", Size = 12L * 1024 * 1024 * 1024 }
            }
        });
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        var entry = Assert.Single(results);
        Assert.Equal(MatchStatus.PlexAndRadarr, entry.Status);
        Assert.Equal("Encanto", entry.RadarrMovie!.Title);
        Assert.Equal(MatchConfidence.High, entry.MatchConfidence);
        Assert.Contains(entry.MatchReasons, r => r.Method == MatchMethod.FolderPath && r.Link == "Plex↔Radarr");
    }

    [Fact]
    public async Task ExternalIdFallback_LinksPlexMovieAndShowByTmdbAndTvdb()
    {
        var (service, db, _) = CreateService();

        db.RadarrMovieRecords.Add(new RadarrMovieRecord
        {
            Id = 1,
            RadarrMovieId = 100,
            RadarrInstanceId = 1,
            Title = "Spirited Away",
            Year = 2001,
            TmdbId = 129,
            Path = "/movies/Spirited Away (2001)"
        });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "p-chihiro",
            Title = "Le Voyage de Chihiro",
            Year = 2001,
            TmdbId = 129,
            MediaFiles = new List<PlexMovieFileRecord>
            {
                new() { FilePath = "/anime/Chihiro/chihiro.mkv", Size = 8L * 1024 * 1024 * 1024 }
            }
        });

        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 50, SonarrInstanceId = 1, Title = "Bluey", TvdbId = 353549, Path = "/tv/Bluey" };
        db.SonarrSeriesRecords.Add(series);
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 501, SonarrSeriesRecordId = 1, Series = series, SeasonNumber = 3, EpisodeNumber = 50, Title = "Surprise", Monitored = true });

        db.PlexShowRecords.Add(new PlexShowRecord { PlexKey = "show-bluey", Title = "Bluey FR", TvdbId = 353549 });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            PlexKey = "ep-bluey-50",
            ShowPlexKey = "show-bluey",
            SeasonNumber = 3,
            EpisodeNumber = 50,
            Title = "Surprise",
            MediaFiles = new List<PlexEpisodeFileRecord>
            {
                new() { FilePath = "/kids/Bluey_Different_Folder/S03/ep50.mkv", Size = 500L * 1024 * 1024 }
            }
        });

        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        Assert.Equal(2, results.Count);
        var movieEntry = Assert.Single(results, r => r.PlexMovie != null);
        Assert.Equal(MatchStatus.PlexAndRadarr, movieEntry.Status);
        Assert.Contains(movieEntry.MatchReasons, r => r.Method == MatchMethod.ExternalId);

        var epEntry = Assert.Single(results, r => r.PlexEpisode != null);
        Assert.Equal(MatchStatus.PlexAndSonarr, epEntry.Status);
        Assert.Contains(epEntry.MatchReasons, r => r.Method == MatchMethod.ExternalId);
    }

    [Fact]
    public async Task MultiEpisodeWithoutHyphen_AndDuplicatePlexPaths_ExpandAndGroupSeason()
    {
        var (service, db, _) = CreateService();

        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 6, SonarrInstanceId = 1, Title = "Iron Man", Path = "/tv/Iron Man" };
        db.SonarrSeriesRecords.Add(series);
        var ep1 = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 943, SonarrSeriesRecordId = 1, Series = series, SeasonNumber = 1, EpisodeNumber = 1, Title = "Ep 1", Monitored = true };
        var ep2 = new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 944, SonarrSeriesRecordId = 1, Series = series, SeasonNumber = 1, EpisodeNumber = 2, Title = "Ep 2", Monitored = true };
        db.SonarrEpisodeRecords.AddRange(ep1, ep2);

        string filePath = "/tv/Iron Man/Season 01/Iron.Man.S01E01E02.1080p.mkv";
        // Only Episode 1 has Sonarr import history (real-world multi-episode edge case)
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 943,
            SonarrEpisodeRecordId = 1,
            EpisodeRecord = ep1,
            EventType = "downloadFolderImported",
            SourcePath = filePath,
            ImportedPath = filePath,
            Date = DateTime.UtcNow.AddDays(-20)
        });

        // Plex creates TWO episode records pointing to the SAME FilePath
        db.PlexEpisodeRecords.AddRange(
            new PlexEpisodeRecord { PlexKey = "pk1", ShowPlexKey = "show1", SeasonNumber = 1, EpisodeNumber = 1, Title = "Ep 1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = filePath, Size = 1_500_000_000 } } },
            new PlexEpisodeRecord { PlexKey = "pk2", ShowPlexKey = "show1", SeasonNumber = 1, EpisodeNumber = 2, Title = "Ep 2", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = filePath, Size = 1_500_000_000 } } });

        // User watched pk2 (the second episode key)
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { TautulliRowId = 99, PlexKey = "pk2", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-5), Duration = 1200, PercentComplete = 100 });
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        // Both episodes are covered by the single S01E01E02 file -> grouped as complete Season 01!
        var season = Assert.Single(results);
        Assert.True(season.IsSeasonGroup);
        Assert.Equal(MatchStatus.PlexAndSonarr, season.Status);
        Assert.Equal(2, season.EpisodeCount);
        Assert.Single(season.TautulliHistory); // Watch on pk2 was preserved!
        var child = Assert.Single(season.GroupedEntries);
        Assert.Equal(2, child.SonarrEpisode2!.EpisodeNumber);
        Assert.Single(child.AdditionalPlexEpisodes);
        Assert.Contains(child.MatchReasons, r => r.Method == MatchMethod.MultiEpisode);
    }

    [Fact]
    public async Task CrossSeededTorrents_PreservesAllLinkedTorrentsAndActiveSeedingState()
    {
        var (service, db, _) = CreateService();

        string fileName = "John.Wick.Chapter.4.2023.2160p.mkv";
        long size = 20L * 1024 * 1024 * 1024;

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "p-jw4",
            Title = "John Wick 4",
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = $"/movies/John Wick 4/{fileName}", Size = size } }
        });

        // First torrent is paused, second (cross-seed) is actively seeding
        db.TorrentRecords.AddRange(
            new TorrentRecord { Hash = "hash-paused", Name = fileName, State = "pausedUP", Size = size },
            new TorrentRecord { Hash = "hash-active", Name = fileName, State = "stalledUP", Category = "movies.cross-seed", Size = size });
        db.TorrentFileRecords.AddRange(
            new TorrentFileRecord { TorrentHash = "hash-paused", Name = fileName, Size = size },
            new TorrentFileRecord { TorrentHash = "hash-active", Name = fileName, Size = size });

        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        var entry = Assert.Single(results);
        Assert.Equal(MatchStatus.PlexAndQbit, entry.Status);
        Assert.Equal(2, entry.LinkedTorrents.Count);
        Assert.Equal("hash-active", entry.Torrent!.Hash); // Prefers actively seeding torrent
        Assert.True(entry.IsSeeding);
        Assert.Equal(size, entry.TotalSize); // Never double-counted
        Assert.Contains(entry.MatchReasons, r => r.Method == MatchMethod.CrossSeed);
    }

    [Fact]
    public async Task DownloadIdHashBridge_LinksRenamedTorrentToRadarrAndPlex()
    {
        var (service, db, _) = CreateService();

        var movie = new RadarrMovieRecord { Id = 1, RadarrMovieId = 77, RadarrInstanceId = 1, Title = "Arrival", Year = 2016, Path = "/movies/Arrival (2016)" };
        db.RadarrMovieRecords.Add(movie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            RadarrInstanceId = 1,
            RadarrMovieRecordId = 1,
            MovieId = 77,
            EventType = "downloadFolderImported",
            SourcePath = "/unpack/totally_different_temp_name.mkv",
            ImportedPath = "/movies/Arrival (2016)/Arrival (2016).mkv",
            DownloadId = "ABCDEF1234567890",
            Date = DateTime.UtcNow.AddDays(-5)
        });

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "p-arrival",
            Title = "Arrival",
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "/movies/Arrival (2016)/Arrival (2016).mkv", Size = 9L * 1024 * 1024 * 1024 } }
        });

        // Torrent has a completely different filename, but matching hash (case-insensitive)
        db.TorrentRecords.Add(new TorrentRecord { Hash = "abcdef1234567890", Name = "Arrival.Release", State = "uploading" });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "abcdef1234567890", Name = "orig_scene_name.mkv", Size = 9L * 1024 * 1024 * 1024 });

        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        var entry = Assert.Single(results);
        Assert.Equal(MatchStatus.AllThreeRadarr, entry.Status);
        Assert.Equal("abcdef1234567890", entry.Torrent!.Hash);
        Assert.Contains(entry.MatchReasons, r => r.Method == MatchMethod.DownloadHash);
    }

    [Fact]
    public async Task ExactByteSizeFallback_LinksUniqueMatch_AndDoesNotMislinkAmbiguousSizes()
    {
        var (service, db, _) = CreateService();

        long uniqueSize = 4_321_987_654L;
        long sharedSize = 2_000_000_000L;

        db.PlexMovieRecords.AddRange(
            new PlexMovieRecord { PlexKey = "p1", Title = "Unique Movie", MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "/movies/Unique/unique_renamed.mkv", Size = uniqueSize } } },
            new PlexMovieRecord { PlexKey = "p2", Title = "Ambig A", MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "/movies/AmbigA/a.mkv", Size = sharedSize } } },
            new PlexMovieRecord { PlexKey = "p3", Title = "Ambig B", MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "/movies/AmbigB/b.mkv", Size = sharedSize } } });

        db.TorrentRecords.AddRange(
            new TorrentRecord { Hash = "h-unique", Name = "Unique.Scene.mkv", State = "pausedUP" },
            new TorrentRecord { Hash = "h-ambig", Name = "Unknown.Shared.mkv", State = "pausedUP" });
        db.TorrentFileRecords.AddRange(
            new TorrentFileRecord { TorrentHash = "h-unique", Name = "Unique.Scene.mkv", Size = uniqueSize },
            new TorrentFileRecord { TorrentHash = "h-ambig", Name = "Unknown.Shared.mkv", Size = sharedSize });

        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        var uniqueEntry = Assert.Single(results, r => r.PlexMovie?.PlexKey == "p1");
        Assert.Equal(MatchStatus.PlexAndQbit, uniqueEntry.Status);
        Assert.Equal(MatchConfidence.Heuristic, uniqueEntry.MatchConfidence);
        Assert.Contains(uniqueEntry.MatchReasons, r => r.Method == MatchMethod.ExactSize);

        // Ambiguous torrent must remain QbitOnly (never guess!)
        var ambigQbit = Assert.Single(results, r => r.Torrent?.Hash == "h-ambig");
        Assert.Equal(MatchStatus.QbitOnly, ambigQbit.Status);
    }

    [Fact]
    public async Task EveryTorrentOfAFileMatchedBySizeStays()
    {
        var (service, db, _) = CreateService();
        const long size = 50L * 1024 * 1024;
        db.PlexMovieRecords.Add(new PlexMovieRecord { PlexKey = "p", Title = "Movie", MediaFiles = [new() { FilePath = "/movies/Movie/renamed.mkv", Size = size }] });
        foreach (var hash in new[] { "a", "b" })
        {
            db.TorrentRecords.Add(new TorrentRecord { Hash = hash, Name = "Movie.2019.mkv", State = "stalledUP" });
            db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = hash, Name = "Movie.2019.mkv", Size = size });
        }
        await db.SaveChangesAsync();

        Assert.Equal(["a", "b"], Assert.Single(await service.GetMatchedMediaAsync()).LinkedTorrents.Select(t => t.Hash).Order());
    }

    [Fact]
    public async Task ADiscIsOneDownloadWithAllOfItsTorrents()
    {
        var (service, db, _) = CreateService();
        const long size = 50L * 1024 * 1024;
        foreach (var (hash, name) in new[] { ("a", "One.2019"), ("b", "One.2019"), ("c", "Two.2020") })
        {
            db.TorrentRecords.Add(new TorrentRecord { Hash = hash, Name = name, State = "stalledUP" });
            foreach (var i in new[] { 1, 2 })
                db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = hash, Name = $"{name}/BDMV/STREAM/0000{i}.m2ts", Size = size * i });
            db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = hash, Name = $"{name}/BDMV/index.bdmv", Size = 100 });
        }
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        // Both discs have a 00001.m2ts.
        Assert.Equal(["One.2019", "Two.2020"], results.Select(r => r.FileName));
        Assert.All(results, r => Assert.Equal((MatchStatus.QbitOnly, size * 3), (r.Status, r.TotalSize)));
        Assert.Equal(["a", "b"], AppLinks.Torrents(results[0].GroupedEntries).Select(t => t.Hash).Order());
    }

    [Theory]
    [InlineData("Movie.2019.1080p.WEB.X264-GRP", null, 1)]
    // A sample does not stand for the movie.
    [InlineData("Movie.2019.1080p.WEB.X264-GRP", "Sample/sample.mkv", 1)]
    [InlineData("Some.Game-GRP", null, 0)]
    public async Task AMovieInRarFilesIsADownload_ButAGameIsNot(string name, string? sample, int found)
    {
        var (service, db, _) = CreateService();
        db.TorrentRecords.Add(new TorrentRecord { Hash = "h", Name = name, State = "stalledUP" });
        foreach (var part in new[] { "rar", "r00" })
            db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "h", Name = $"{name}/file.{part}", Size = 50L * 1024 * 1024 });
        if (sample != null) db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "h", Name = $"{name}/{sample}", Size = 1024 });
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        Assert.Equal(found, results.Count);
        Assert.All(results, r => Assert.True(r.TotalSize >= 100L * 1024 * 1024));
    }

    [Fact]
    public async Task RarFilesThatSonarrUnpackedBelongToTheEpisode()
    {
        var (service, db, _) = CreateService();
        await AddSeasonAsync(db, "RAR", 1000);
        db.TorrentRecords.Add(new TorrentRecord { Hash = "rar", Name = "Show.S01E01.720p.HDTV.x264-GRP", State = "stalledUP" });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "rar", Name = "Show.S01E01.720p.HDTV.x264-GRP/show.rar", Size = 50L * 1024 * 1024 });
        await db.SaveChangesAsync();

        var episode = Assert.Single(await service.GetMatchedMediaAsync());

        Assert.True(episode.IsSeeding);
        Assert.Equal((MatchStatus.AllThreeSonarr, 1000L), (episode.Status, episode.TotalSize));
    }

    [Fact]
    public async Task RenamedSeasonPack_LinksEachFileToItsEpisode()
    {
        var (service, db, _) = CreateService();
        await AddSeasonAsync(db, "PACK", 1000, 2000);
        db.TorrentRecords.Add(new TorrentRecord { Hash = "pack", Name = "A.Scene.Pack", State = "uploading" });
        db.TorrentFileRecords.AddRange(
            new TorrentFileRecord { TorrentHash = "pack", Name = "A.Scene.Pack/scene.s01e02.mkv", Size = 2000 },
            new TorrentFileRecord { TorrentHash = "pack", Name = "A.Scene.Pack/scene.s01e01.mkv", Size = 1000 },
            new TorrentFileRecord { TorrentHash = "pack", Name = "A.Scene.Pack/interview.mkv", Size = 3000 });
        await db.SaveChangesAsync();

        var season = Assert.Single(await service.GetMatchedMediaAsync(), r => r.IsSeasonGroup);

        // Otherwise the season would look unused while it still seeds.
        Assert.True(season.IsSeeding);
        Assert.Equal([(1, 1000L), (2, 2000L)], season.GroupedEntries.Select(e => (e.SonarrEpisode!.EpisodeNumber, e.TorrentFile!.Size)).Order());
        Assert.All(season.GroupedEntries, e => Assert.Contains(e.MatchReasons, r => r.Method == MatchMethod.DownloadHash));
    }

    [Fact]
    public async Task RenamedDownloadOfOneEpisode_NeedsNoEpisodeNumber()
    {
        var (service, db, _) = CreateService();
        await AddSeasonAsync(db, "ONE", 1000);
        db.TorrentRecords.Add(new TorrentRecord { Hash = "one", Name = "a1b2c3", State = "uploading" });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "one", Name = "a1b2c3.mkv", Size = 1000 });
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        Assert.Equal("one", Assert.Single(results).Torrent?.Hash);
        Assert.True(results[0].IsSeeding);
    }

    [Theory]
    [InlineData("other.name.s01e02.mkv", 2)]
    // Never a guess.
    [InlineData("other.name.s01e03.mkv", null)]
    [InlineData("other.name.mkv", null)]
    public async Task EpisodesOfTheSameSize_AreToldApartByTheirNumber(string download, int? linkedTo)
    {
        var (service, db, _) = CreateService();
        const long size = 50L * 1024 * 1024;
        await AddSeasonAsync(db, null, size, size);
        db.TorrentRecords.Add(new TorrentRecord { Hash = "h", Name = "other", State = "uploading" });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "h", Name = download, Size = size });
        await db.SaveChangesAsync();

        var files = (await service.GetMatchedMediaAsync()).SelectMany(r => r.IsSeasonGroup ? r.GroupedEntries : [r]).ToList();

        Assert.Equal(linkedTo, Assert.Single(files, f => f.Torrent != null).SonarrEpisode?.EpisodeNumber);
    }

    /// <summary>A season that Sonarr imported under new names, with a file of each size.</summary>
    private static async Task AddSeasonAsync(AppDbContext db, string? downloadId, params long[] sizes)
    {
        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Show" });
        foreach (var (size, i) in sizes.Select((s, i) => (s, i + 1)))
        {
            var file = $"/tv/Show/Season 01/Show - S01E{i:D2}.mkv";
            db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = i, SonarrEpisodeId = 100 + i, SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = i, Title = $"E{i}" });
            db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
            {
                SonarrInstanceId = 1, SonarrEpisodeRecordId = i, EpisodeId = 100 + i, EventType = "downloadFolderImported",
                SourcePath = $"/unpacked/{i}.mkv", ImportedPath = file, DownloadId = downloadId, Date = DateTime.UtcNow
            });
            db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = $"e{i}", Title = $"E{i}", SeasonNumber = 1, EpisodeNumber = i, MediaFiles = [new() { FilePath = file, Size = size }] });
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ManualMatchOverride_IsLockedFromAutomaticFallbacks()
    {
        var (service, db, manualMatchService) = CreateService();

        db.RadarrMovieRecords.Add(new RadarrMovieRecord
        {
            Id = 1,
            RadarrMovieId = 99,
            RadarrInstanceId = 1,
            Title = "Auto Candidate",
            TmdbId = 12345,
            Path = "/movies/SameFolder"
        });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "p-locked",
            Title = "Locked Movie",
            TmdbId = 12345,
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "/movies/SameFolder/locked.mkv", Size = 5L * 1024 * 1024 * 1024 } }
        });

        // User explicitly mapped locked.mkv to PlexOnly (no RadarrMovieId)
        manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch>
            {
                new() { FileName = "locked.mkv", PlexKey = "p-locked", RadarrMovieId = null }
            });

        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        var lockedEntry = Assert.Single(results, r => r.FileName == "locked.mkv");
        Assert.True(lockedEntry.IsManualMatch);
        Assert.Equal(MatchStatus.PlexOnly, lockedEntry.Status);
        Assert.Null(lockedEntry.RadarrMovie); // Tier 2 ExternalId/FolderPath did NOT override manual lock
        Assert.Equal(MatchConfidence.Manual, lockedEntry.MatchConfidence);
        Assert.Contains(lockedEntry.MatchReasons, r => r.Method == MatchMethod.Manual);
    }

    [Fact]
    public async Task MovieInSeveralInstances_LinksToTheOneForThatLibrary()
    {
        var (service, db, _) = CreateService();
        db.RadarrInstances.Add(new RadarrInstance { Id = 2, Name = "Radarr 4K", Url = "http://radarr4k", ApiKey = "key" });
        db.RadarrMovieRecords.AddRange(
            new RadarrMovieRecord { Id = 1, RadarrMovieId = 10, RadarrInstanceId = 1, TmdbId = 7, Title = "Tenet", Path = "/data/media/movies/Tenet (2020)" },
            new RadarrMovieRecord { Id = 2, RadarrMovieId = 20, RadarrInstanceId = 2, TmdbId = 7, Title = "Tenet", Path = "/data/media/movies-4k/Tenet (2020)" });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "p1", Title = "Tenet", TmdbId = 7,
            MediaFiles =
            [
                new() { FilePath = "/data/movies-4k/Tenet (2020)/tenet.2160p.mkv", Size = 100 },
                new() { FilePath = "/data/other/Tenet (2020)/tenet.unknown.mkv", Size = 90 }
            ]
        });
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        Assert.Equal(2, results.Single(e => e.FileName == "tenet.2160p.mkv").RadarrMovie?.RadarrInstanceId);
        Assert.Null(results.Single(e => e.FileName == "tenet.unknown.mkv").RadarrMovie);
    }

    [Fact]
    public async Task TwoPartsWithTheSameEpisodeNumber_KeepTheirOwnTorrentFile()
    {
        var (service, db, _) = CreateService();
        AddTwoParts(db);
        await db.SaveChangesAsync();

        var entries = Flatten(await service.GetMatchedMediaAsync());

        foreach (var part in new[] { 1, 2 })
        {
            var entry = entries.Single(e => e.FileName == $"Show.S11E22.Part {part}.mkv");
            Assert.Equal(MatchStatus.AllThreeSonarr, entry.Status);
            Assert.Equal(part * 100, entry.TorrentFile?.Size);
        }
    }

    [Fact]
    public async Task ManualMatch_UsesTheNamedFileOfAnEpisodeWithTwoFiles()
    {
        var (service, db, manual) = CreateService();
        AddTwoParts(db);
        await db.SaveChangesAsync();
        manual.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ManualMatch { FileName = "Show.S11E22.Part 2.mkv", PlexKey = "e1", TorrentHash = "pack" }]);

        var entry = Flatten(await service.GetMatchedMediaAsync()).Single(e => e.IsManualMatch);

        Assert.Equal(200, entry.PlexEpisodeFile?.Size);
    }

    [Fact]
    public async Task ManualMatchUnderAnotherFileName_DoesNotListThePlexFileTwice()
    {
        var (service, db, manual) = CreateService();
        db.PlexMovieRecords.Add(new PlexMovieRecord { PlexKey = "p1", Title = "Film", MediaFiles = [new() { FilePath = "/data/movies/Film/new.mkv", Size = 100 }] });
        AddTorrent(db, 1, "hash", ("old.mkv", 100));
        await db.SaveChangesAsync();
        manual.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ManualMatch { FileName = "old.mkv", PlexKey = "p1", TorrentHash = "hash" }]);

        var entry = Assert.Single(await service.GetMatchedMediaAsync());

        Assert.Equal("old.mkv", entry.FileName);
        Assert.True(entry.IsManualMatch);
        Assert.Equal(MatchStatus.PlexAndQbit, entry.Status);
    }

    [Fact]
    public async Task ExtraFilesOfALinkedTorrent_AreNotUnlinkedDownloads()
    {
        var (service, db, _) = CreateService();
        db.PlexMovieRecords.Add(new PlexMovieRecord { PlexKey = "p1", Title = "Film", MediaFiles = [new() { FilePath = "/data/movies/Film/film.mkv", Size = 100 }] });
        AddTorrent(db, 1, "used", ("film.mkv", 100), ("deleted scenes.mkv", 5));
        AddTorrent(db, 2, "leftover", ("other.mkv", 50));
        await db.SaveChangesAsync();

        var results = await service.GetMatchedMediaAsync();

        Assert.Equal("other.mkv", Assert.Single(results, e => e.Status == MatchStatus.QbitOnly).FileName);
        Assert.DoesNotContain(results, e => e.FileName == "deleted scenes.mkv");
    }

    [Fact]
    public async Task SameTorrentOnTwoInstances_IsMatchedOnce()
    {
        var (service, db, _) = CreateService();
        db.PlexMovieRecords.Add(new PlexMovieRecord { PlexKey = "p1", Title = "Film", MediaFiles = [new() { FilePath = "/data/movies/Film/film.mkv", Size = 100 }] });
        AddTorrent(db, 1, "hash", ("film.mkv", 100));
        AddTorrent(db, 2, "hash", ("film.mkv", 100));
        db.TorrentRecords.Local.Single(t => t.Id == 1).State = "stoppedUP";
        await db.SaveChangesAsync();

        var entry = Assert.Single(await service.GetMatchedMediaAsync());

        Assert.Equal(MatchStatus.PlexAndQbit, entry.Status);
        Assert.Single(entry.LinkedTorrents);
        Assert.True(entry.IsSeeding);
    }

    private static List<MatchedMediaEntry> Flatten(List<MatchedMediaEntry> entries) =>
        entries.SelectMany(e => e.GroupedEntries.Count > 0 ? e.GroupedEntries : [e]).ToList();

    private static void AddTorrent(AppDbContext db, int id, string hash, params (string Name, long Size)[] files)
    {
        db.TorrentRecords.Add(new TorrentRecord { Id = id, Hash = hash, Name = hash, State = "stalledUP" });
        db.TorrentFileRecords.AddRange(files.Select(f => new TorrentFileRecord { TorrentRecordId = id, TorrentHash = hash, Name = f.Name, Size = f.Size }));
    }

    // Plex keeps both files under episode 22, while Sonarr has them as episodes 22 and 23.
    private static void AddTwoParts(AppDbContext db)
    {
        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Show", Path = "/data/media/tv/Show" });
        db.PlexShowRecords.Add(new PlexShowRecord { PlexKey = "s1", Title = "Show" });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            PlexKey = "e1", ShowPlexKey = "s1", Title = "Part", SeasonNumber = 11, EpisodeNumber = 22,
            MediaFiles = [.. new[] { 1, 2 }.Select(n => new PlexEpisodeFileRecord { FilePath = $"/data/tv/Show/Season 11/Show.S11E22.Part {n}.mkv", Size = n * 100 })]
        });
        foreach (var n in new[] { 1, 2 })
        {
            var path = $"/data/media/tv/Show/Season 11/Show.S11E22.Part {n}.mkv";
            db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = n, SonarrEpisodeId = n, SonarrSeriesRecordId = 1, SeasonNumber = 11, EpisodeNumber = 21 + n, FileId = n, FilePath = path });
            db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
            {
                SonarrHistoryId = n, SonarrInstanceId = 1, EpisodeId = n, SonarrEpisodeRecordId = n, EventType = "downloadFolderImported",
                Date = DateTime.UtcNow, FileId = n, DownloadId = "PACK", SourcePath = $"/data/torrents/pack/Show.S11E22.Part {n}.mkv", ImportedPath = path
            });
        }
        AddTorrent(db, 1, "pack", ("pack/Show.S11E22.Part 1.mkv", 100), ("pack/Show.S11E22.Part 2.mkv", 200));
    }
}
