using Microsoft.EntityFrameworkCore;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

/// <summary>A database with one Radarr and one Sonarr, for tests that match titles in it.</summary>
public abstract class MatchingTestBase
{
    protected readonly DbContextOptions<AppDbContext> _options;
    protected readonly Mock<IUserMappingService> _mappingService = new();
    protected readonly Mock<IManualMatchService> _manualMatchService = new();

    protected MatchingTestBase()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using (var db = CreateContext())
        {
            db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
            db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
            db.SaveChanges();
        }

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch>());
    }

    protected AppDbContext CreateContext() => new AppDbContext(_options);

    protected MediaMatchingService CreateService()
    {
        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => CreateContext());
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => CreateContext());

        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());

        return Parts.Matching(dbFactory.Object, Parts.Rules(_mappingService.Object), _manualMatchService.Object);
    }
}
