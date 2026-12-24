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
    public async Task AddAndDeleteMapping_PersistChangesAndInvalidateMatchCache()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var cache = new MediaMatchCache();
        var service = new UserMappingService(factory, NullLogger<UserMappingService>.Instance, cache);

        cache.Set([new MatchedMediaEntry { FileName = "cached.mkv" }]);

        var mapping = new UserMapping { SeerUsername = "seer_alice", TautulliUsername = "plex_alice" };
        await service.AddMappingAsync(mapping);

        Assert.False(cache.TryGet(out _));
        Assert.Equal("plex_alice", await service.GetTautulliUserAsync("seer_alice"));

        cache.Set([new MatchedMediaEntry { FileName = "cached.mkv" }]);
        await service.DeleteMappingAsync(mapping.Id);

        Assert.False(cache.TryGet(out _));
        Assert.Null(await service.GetTautulliUserAsync("seer_alice"));
        Assert.Empty(await service.GetMappingsAsync());
    }
}
