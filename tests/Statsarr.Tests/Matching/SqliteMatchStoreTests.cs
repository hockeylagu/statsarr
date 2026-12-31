using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

public class SqliteMatchStoreTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    [Fact]
    public async Task EveryValueIsSavedInItsOwnColumn()
    {
        // Each number is different and each flag is set in another row, so that no two columns look the same.
        List<MatchedMediaEntry> entries =
        [
            new()
            {
                FileName = "Movie.mkv", Status = MatchStatus.AllThreeRadarr, MatchConfidence = MatchConfidence.Heuristic, SeasonNumber = 3, EpisodeCount = 4,
                VerifiedBytes = 5, PlexShowTvdbId = 6, DeletionLevel = DeletionPriority.Important, DeletionScore = 55, Hold = HoldReason.Paused, DeletionRule = "rule",
                RetentionPolicy = RetentionPolicyType.KeepUntilDate, RetentionKeepUntil = new DateOnly(2031, 2, 3), ChosenBy = ChoiceOrigin.PersonWithReason, RetentionSource = "source",
                PlexMovie = new() { Id = 11, PlexKey = "p", Title = "Movie" }, PlexFile = new() { Id = 12, FilePath = "/Movie.mkv", Size = 1 },
                RadarrMovie = new() { Id = 13, Title = "Movie" }, RadarrHistory = new() { Id = 14 },
                PlexEpisode = new() { Id = 15, PlexKey = "e", Title = "E" }, PlexEpisodeFile = new() { Id = 16, FilePath = "/E.mkv" },
                AdditionalPlexEpisodes = [new() { Id = 17, PlexKey = "e2", Title = "E2" }],
                SonarrSeries = new() { Id = 18, Title = "Show" }, SonarrEpisode = new() { Id = 19 }, SonarrEpisode2 = new() { Id = 20 },
                AdditionalSonarrEpisodes = [new() { Id = 21 }], SonarrHistory = new() { Id = 22 },
                Torrent = new() { Id = 23, Hash = "h", Name = "T", State = "pausedUP" }, TorrentFile = new() { Id = 24, TorrentHash = "h", Name = "Movie.mkv", Size = 7 },
                LinkedTorrents = [new() { Id = 25, Hash = "h2", Name = "T2", State = "pausedUP" }], TautulliHistory = [new() { Id = 26, User = "u", PlexKey = "p" }],
                SeerRequest = new() { Id = 27, Title = "Movie" },
                MatchReasons = [new("Plex", MatchMethod.ExactSize, "match")], DeletionReasons = [new("rule", "delete", 55)]
            },
            new() { FileName = "season", IsSeasonGroup = true, GroupedEntries = [new() { FileName = "episode", SonarrSeries = new() { Id = 28, Title = "Show" } }] },
            new() { FileName = "torrent", IsTorrentGroup = true, GroupedEntries = [new() { FileName = "a", Torrent = new() { Id = 29, Hash = "a", Name = "A" } }, new() { FileName = "b" }] },
            new() { FileName = "incomplete", IncompleteSeason = true },
            new() { FileName = "manual", IsManualMatch = true },
            new() { FileName = "favorite", IsSuggestedFavorite = true },
            new() { FileName = "paused", IsDeletionPausedDueToStaleSync = true },
            new() { FileName = "dropped", IsDropped = true },
            new() { FileName = "unmonitor", ShouldUnmonitor = true },
            new() { FileName = "seeding", Torrent = new() { Hash = "s", Name = "S", State = "uploading" } },
            new() { FileName = "downloaded", PlexFile = new() { FilePath = "/d.mkv" } },
            new() { FileName = "only in Radarr", RadarrMovie = new() { Title = "R", FilePath = "/r.mkv" } },
            new() { FileName = "kept", RetentionPolicy = RetentionPolicyType.KeepForever }
        ];

        using var factory = TestDbContextFactory.CreateSqlite();
        await new SqliteMatchStore(factory).SaveAsync(entries, "key");

        using var db = factory.CreateDbContext();
        var titles = await db.Titles.AsNoTracking().Include(t => t.Score).Include(t => t.Files).OrderBy(t => t.Id).ToListAsync();
        Assert.Equal((13, "episode, a, b"), (titles.Count, string.Join(", ", titles.SelectMany(t => t.Files).Select(f => f.FileName))));
        // A new column needs a value above that no other column has. These two are filled later, or the same by nature.
        AssertAllDiffer(titles, nameof(TitleRecord.SortOrder), nameof(TitleRecord.GroupId), nameof(TitleRecord.Frees), nameof(TitleRecord.ShowFrees), nameof(TitleRecord.IsMissingOnDisk), nameof(TitleRecord.IsInLibrary), nameof(TitleRecord.ChangedAt));
        AssertAllDiffer(titles.Select(t => t.Score!).ToList(), nameof(TitleScoreRecord.Choices));

        void AssertAllDiffer<T>(List<T> rows, params string[] except) where T : class
        {
            var columns = db.Model.FindEntityType(typeof(T))!.GetProperties().Where(p => !except.Contains(p.Name));
            var same = columns.GroupBy(c => string.Join("|", rows.Select(r => c.PropertyInfo!.GetValue(r) switch { true => "1", false or null => "", Enum e => $"{(int)(object)e}", var v => $"{v}" }))).Where(g => g.Count() > 1);
            Assert.Empty(same.Select(g => string.Join(", ", g.Select(p => p.Name))));
        }
    }

    [Fact]
    public async Task ASeasonIsLoadedWithItsEpisodesAndWhatTheyAreLinkedTo()
    {
        // The tables are read at the same time.
        using var factory = TestDbContextFactory.CreateSqliteFile(_file);
        var series = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Show", SonarrInstance = new() { Name = "Sonarr", Url = "http://sonarr", ApiKey = "k" } };
        var episode = new SonarrEpisodeRecord { SonarrEpisodeId = 2, Series = series, SeasonNumber = 1, EpisodeNumber = 1, Title = "Pilot" };
        var torrent = new TorrentRecord { Hash = "h", Name = "Show.S01", State = "uploading", QbittorrentInstanceId = 1 };
        var crossSeed = new TorrentRecord { Hash = "h2", Name = "Show.S01.Other", State = "pausedUP", QbittorrentInstanceId = 1 };
        var play = new TautulliHistoryRecord { TautulliRowId = 1, User = "viewer", PlexKey = "e1", WatchedAt = DateTime.UtcNow };
        using (var db = factory.CreateDbContext())
        {
            db.AddRange(episode, torrent, crossSeed, play);
            db.SaveChanges();
        }
        MatchedMediaEntry Season() => new()
        {
            FileName = "Show - Season 01", IsSeasonGroup = true, SeasonNumber = 1, EpisodeCount = 1, SonarrSeries = series,
            DeletionLevel = DeletionPriority.Low, DeletionScore = 30, DeletionReasons = [new("unwatched", "Not watched", 30)],
            GroupedEntries = [new() { FileName = "Show.S01E01.mkv", SonarrEpisode = episode, Torrent = torrent, LinkedTorrents = [torrent, crossSeed], TautulliHistory = [play] }]
        };
        var store = new SqliteMatchStore(factory);
        await store.SaveAsync([Season()], "old");
        // Saving again replaces what was there.
        await store.SaveAsync([Season()], "key");

        var season = Assert.Single(await store.LoadHydratedAsync());
        Assert.Equal(("Show", 30, "Not watched"), (season.SonarrSeries?.Title, season.DeletionScore, Assert.Single(season.DeletionReasons).Description));
        var loaded = Assert.Single(season.GroupedEntries);
        Assert.Equal(("Pilot", "Show"), (loaded.SonarrEpisode?.Title, loaded.SonarrEpisode?.Series?.Title));
        Assert.Equal(["h", "h2"], loaded.LinkedTorrents.Select(t => t.Hash));
        Assert.Equal("viewer", Assert.Single(loaded.TautulliHistory).User);
        Assert.True(season.IsSeeding);
        Assert.True(await store.IsFreshAsync("key"));
        Assert.Equal("Show - Season 01", Assert.Single(await store.LoadTopLevelAsync()).FileName);
    }

    [Fact]
    public async Task AMatchIsLoadedWithItsImportsAndTheAppTheyAreFrom()
    {
        // The tables are read at the same time.
        using var factory = TestDbContextFactory.CreateSqliteFile(_file);
        var radarr = new RadarrInstance { Name = "Radarr 4K", Url = "http://radarr", ApiKey = "k" };
        var sonarr = new SonarrInstance { Name = "Sonarr", Url = "http://sonarr", ApiKey = "k" };
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Movie", RadarrInstance = radarr };
        var (movieImport, otherImport) = (new RadarrHistoryRecord { RadarrHistoryId = 1, SourcePath = "/movie", RadarrInstance = radarr }, new RadarrHistoryRecord { RadarrHistoryId = 2, SourcePath = "/other", RadarrInstance = radarr });
        var episodeImport = new SonarrHistoryRecord { SonarrHistoryId = 1, SourcePath = "/episode", SonarrInstance = sonarr };
        var torrent = new TorrentRecord { Hash = "h", Name = "Movie", State = "pausedUP", QbittorrentInstanceId = 1 };
        var file = new TorrentFileRecord { TorrentHash = "h", Name = "Movie.mkv", Size = 7, TorrentRecord = torrent };
        using (var db = factory.CreateDbContext())
        {
            db.AddRange(otherImport, movieImport, episodeImport, movie, file, new TorrentFileRecord { TorrentHash = "h", Name = "Other.mkv", Size = 8, TorrentRecord = torrent });
            db.SaveChanges();
        }
        var store = new SqliteMatchStore(factory);
        await store.SaveAsync([new() { FileName = "Movie.mkv", RadarrMovie = movie, RadarrHistory = movieImport, TorrentFile = file }, new() { FileName = "Episode.mkv", SonarrHistory = episodeImport }], "key");

        var rows = await store.LoadHydratedAsync();
        Assert.Equal(("Radarr 4K", "/movie", "Radarr 4K", "Movie.mkv"),
            (rows[0].RadarrMovie?.RadarrInstance?.Name, rows[0].RadarrHistory?.SourcePath, rows[0].RadarrHistory?.RadarrInstance?.Name, rows[0].TorrentFile?.Name));
        Assert.Equal(("/episode", "Sonarr"), (rows[1].SonarrHistory?.SourcePath, rows[1].SonarrHistory?.SonarrInstance?.Name));
    }
}
