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
}
