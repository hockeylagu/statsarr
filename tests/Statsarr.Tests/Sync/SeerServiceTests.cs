using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class SeerServiceTests
{
    private static readonly DateTime Created = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    private static SeerRequest Movie(int id, int media = 5, int status = 5) => new()
    {
        Id = id, Status = status, CreatedAt = Created, UpdatedAt = Created, RequestedBy = new SeerUser { Username = "Ann ", PlexUsername = "ann1" },
        Media = new SeerMedia { TmdbId = id, MediaType = "movie", Status = media }
    };

    private static SeerRequest Show(int id, int media, params (int Number, int Status)[] seasons) => new()
    {
        Id = id, Status = 2, CreatedAt = Created, UpdatedAt = Created, RequestedBy = new SeerUser { Username = "Ann" },
        Media = new SeerMedia { TmdbId = id, TvdbId = 500, MediaType = "tv", Status = media },
        Seasons = seasons.Select(s => new SeerSeason { SeasonNumber = s.Number, Status = s.Status }).ToList()
    };

    private static async Task<List<SeerRequestRecord>> SyncAsync(TestDbContextFactory factory, IEnumerable<object> stored, List<SeerRequest> requests, int? total = null)
    {
        using (var db = factory.CreateDbContext())
        {
            // A recent sync must not limit what is read.
            db.AppConfigs.Add(new AppConfig { Id = 1, SeerUrl = "http://s", SeerApiKey = "key", SeerLastSync = DateTime.UtcNow });
            db.AddRange(stored);
            await db.SaveChangesAsync();
        }
        var client = new Mock<ISeerClient>();
        client.Setup(c => c.GetRequestsAsync("http://s", "key", It.IsAny<int>(), 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, int skip, int take, CancellationToken _) => new SeerRequestPage
            {
                Results = requests.Skip(skip).Take(take).ToList(), PageInfo = new SeerPageInfo { Results = total ?? requests.Count }
            });
        client.Setup(c => c.GetTitleAsync("http://s", "key", It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, string type, int id, CancellationToken _) => id == 404 ? null : $"{type} {id}");
        await new SeerService(client.Object, factory, NullLogger<SeerService>.Instance, new NoStore()).SyncRequestsAsync();
        using var check = factory.CreateDbContext();
        return await check.SeerRequestRecords.OrderBy(r => r.ExternalId).ToListAsync();
    }

    [Fact]
    public async Task FillsAvailabilityOfOldUnchangedRequests()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var rows = await SyncAsync(factory,
            [new SeerRequestRecord { ExternalId = 1, CreatedAt = Created, UpdatedAt = Created, MediaType = "movie", Title = "x" },
             new SeerRequestRecord { ExternalId = 999, MediaType = "movie", Title = "x" },
             new PlexMovieRecord { PlexKey = "1", Title = "One", TmdbId = 1, AddedAt = Created.AddDays(2) },
             new PlexMovieRecord { PlexKey = "2", Title = "Two", TmdbId = 2, AddedAt = Created.AddDays(-2) }],
            Enumerable.Range(1, 150).Select(i => Movie(i)).ToList());

        Assert.Equal(150, rows.Count);
        Assert.All(rows, r => Assert.True(r.Available));
        Assert.Equal(Created.AddDays(2), rows[0].FulfilledAt);
        Assert.Null(rows[1].FulfilledAt);
        Assert.Equal("Ann", rows[0].RequestedByUsername);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    public async Task MovieIsAvailableOnlyWhileInTheLibrary(int media, bool expected)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        Assert.Equal(expected, Assert.Single(await SyncAsync(factory, [], [Movie(1, media)])).Available);
    }

    [Fact]
    public async Task AsksForTheNamesTheLibraryDoesNotHave()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var rows = await SyncAsync(factory,
            [new RadarrMovieRecord { RadarrMovieId = 1, TmdbId = 1, Title = "In Radarr", RadarrInstanceId = 1 },
             new SeerRequestRecord { ExternalId = 3, TmdbId = 3, MediaType = "movie", Title = "Known already", CreatedAt = Created }],
            [Movie(1, 3), Movie(2, 1, 3), Movie(3, 1, 3), Movie(4), Movie(404, 1, 3)]);

        Assert.Equal(["Movie Request", "movie 2", "Known already", "movie 4", "Movie Request"], rows.Select(r => r.Title));
    }

    [Fact]
    public async Task UsesThe4kStatusFor4kRequests()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var missing = Movie(1);
        (missing.Is4k, missing.Media.Status4k) = (true, 3);
        var present = Movie(2, media: 1);
        (present.Is4k, present.Media.Status4k) = (true, 5);

        Assert.Equal([false, true], (await SyncAsync(factory, [], [missing, present])).Select(r => r.Available));
    }

    [Fact]
    public async Task ShowIsAvailableWhenItsRequestedSeasonsAre()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var rows = await SyncAsync(factory,
            [new PlexShowRecord { PlexKey = "10", Title = "Show", TvdbId = 500, AddedAt = Created.AddYears(-1) },
             new PlexEpisodeRecord { PlexKey = "11", ShowPlexKey = "10", SeasonNumber = 2, EpisodeNumber = 1, Title = "a", AddedAt = Created.AddDays(1) },
             new PlexEpisodeRecord { PlexKey = "12", ShowPlexKey = "10", SeasonNumber = 2, EpisodeNumber = 2, Title = "b", AddedAt = Created.AddDays(4) }],
            [Show(1, 4, (2, 5)), Show(2, 4, (2, 5), (3, 2)), Show(3, 7, (2, 5))]);

        Assert.Equal([true, false, false], rows.Select(r => r.Available));
        Assert.Equal(Created.AddDays(4), rows[0].FulfilledAt);
    }

    [Theory]
    [InlineData(4, 2, true)]
    [InlineData(4, 3, false)]
    [InlineData(7, 2, false)]
    public async Task CountsASeasonThatIsCompleteInPlex(int media, int episodesInSonarr, bool expected)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var series = new SonarrSeriesRecord { Id = 1, TvdbId = 500, Title = "Show", SonarrInstance = new SonarrInstance { Name = "s", Url = "u", ApiKey = "k" } };
        var stored = new List<object>
        {
            series, new PlexShowRecord { PlexKey = "10", Title = "Show", TvdbId = 500 },
            new PlexEpisodeRecord { PlexKey = "11", ShowPlexKey = "10", SeasonNumber = 2, EpisodeNumber = 1, Title = "a", AddedAt = Created.AddDays(1) },
            new PlexEpisodeRecord { PlexKey = "12", ShowPlexKey = "10", SeasonNumber = 2, EpisodeNumber = 2, Title = "b", AddedAt = Created.AddDays(3) }
        };
        stored.AddRange(Enumerable.Range(1, episodesInSonarr).Select(i =>
            new SonarrEpisodeRecord { SonarrSeriesRecordId = 1, SonarrEpisodeId = i, SeasonNumber = 2, EpisodeNumber = i, Title = "e" }));

        var row = Assert.Single(await SyncAsync(factory, stored, [Show(1, media, (2, 2))]));

        Assert.Equal(expected, row.Available);
        Assert.Equal(expected ? Created.AddDays(3) : (DateTime?)null, row.FulfilledAt);
    }

    [Fact]
    public async Task KeepsStoredRequestsWhenTheListIsIncompleteOrEmpty()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var rows = await SyncAsync(factory, [new SeerRequestRecord { ExternalId = 9, MediaType = "movie", Title = "x" }], [Movie(1)], total: 2);
        Assert.Equal(2, rows.Count);

        using var empty = TestDbContextFactory.CreateInMemory();
        await Assert.ThrowsAsync<InvalidOperationException>(() => SyncAsync(empty, [new SeerRequestRecord { ExternalId = 9, MediaType = "movie", Title = "x" }], []));
        using var db = empty.CreateDbContext();
        Assert.Equal(1, await db.SeerRequestRecords.CountAsync());
    }

    [Fact]
    public async Task AcceptsAUserWithoutUsername()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var request = JsonSerializer.Deserialize<SeerRequest>(
            """{"id":1,"status":2,"createdAt":"2026-01-10T12:00:00.000Z","updatedAt":"2026-01-10T12:00:00.000Z","requestedBy":{"id":3,"username":null,"plexUsername":"bob1","displayName":"bob1"},"media":{"mediaType":"movie","tmdbId":1,"tvdbId":null,"status":3,"status4k":1,"mediaAddedAt":null},"seasons":[]}""",
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Assert.Equal("bob1", Assert.Single(await SyncAsync(factory, [], [request])).RequestedByUsername);
    }

    [Fact]
    public async Task ClientSaysWhenTheKeyIsRefused()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var client = new SeerClient(new HttpClient(handler), NullLogger<SeerClient>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetRequestsAsync("http://s", "bad"));

        Assert.Contains("API key", error.Message);
        Assert.Contains("filter=all&sort=added&sortDirection=asc", handler.LastRequest!.RequestUri!.Query);
    }
}
