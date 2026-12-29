using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Data;

public class UserMappingServiceTests
{
    [Fact]
    public async Task AddAndDeleteMapping_PersistChangesAndMarkMatchesStale()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var store = new SqliteMatchStore(factory);
        var service = new UserMappingService(factory, NullLogger<UserMappingService>.Instance, store);

        await store.SaveAsync([new MatchedMediaEntry { FileName = "cached.mkv" }], "state-1", await store.GetRevisionAsync());
        Assert.True(await store.IsFreshAsync("state-1"));

        var mapping = new UserMapping { SeerUsername = "seer_alice", TautulliUsername = "plex_alice" };
        await service.AddMappingAsync(mapping);

        Assert.False(await store.IsFreshAsync("state-1"));
        Assert.Equal("plex_alice", await service.GetTautulliUserAsync("seer_alice"));

        await store.SaveAsync([new MatchedMediaEntry { FileName = "cached.mkv" }], "state-1", await store.GetRevisionAsync());
        await service.DeleteMappingAsync(mapping.Id);

        Assert.False(await store.IsFreshAsync("state-1"));
        Assert.Null(await service.GetTautulliUserAsync("seer_alice"));
        Assert.Empty(await service.GetMappingsAsync());
    }

    [Fact]
    public async Task AddMapping_KeepsOneLinkForEachSeerName()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var service = new UserMappingService(factory, NullLogger<UserMappingService>.Instance);

        Assert.True(await service.AddMappingAsync(new UserMapping { SeerUsername = "alice", TautulliUsername = "plex_alice" }));
        Assert.False(await service.AddMappingAsync(new UserMapping { SeerUsername = "Alice", TautulliUsername = "other" }));

        Assert.Equal("plex_alice", Assert.Single(await service.GetMappingsAsync()).TautulliUsername);
    }

    [Fact]
    public async Task GetNames_ListsRequestersWithoutPlaysFirst()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            db.TautulliHistoryRecords.AddRange(
                new TautulliHistoryRecord { TautulliRowId = 1, User = "bob" },
                new TautulliHistoryRecord { TautulliRowId = 2, User = "plex_carl" },
                new TautulliHistoryRecord { TautulliRowId = 3, User = "bob" });
            db.SeerRequestRecords.AddRange(
                new SeerRequestRecord { ExternalId = 1, RequestedByUsername = "Bob" },
                new SeerRequestRecord { ExternalId = 2, RequestedByUsername = "carl", PlexUsername = "plex_carl" },
                new SeerRequestRecord { ExternalId = 3, RequestedByUsername = "zoe" });
            await db.SaveChangesAsync();
        }
        var names = await new UserMappingService(factory, NullLogger<UserMappingService>.Instance).GetNamesAsync();

        Assert.Equal(["bob", "plex_carl"], names.Viewers);
        Assert.Equal(["zoe"], names.Unmatched);
        Assert.Equal(["zoe", "Bob", "carl"], names.Requesters);
    }
}
