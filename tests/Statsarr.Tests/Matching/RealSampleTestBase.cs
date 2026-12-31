using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

public abstract class RealSampleTestBase
{
    protected readonly Mock<IUserMappingService> _mappingService = new();
    protected readonly Mock<IManualMatchService> _manualMatchService = new();

    protected (MediaMatchingService Service, AppDbContext Db) CreateService()
    {
        string dbName = Guid.NewGuid().ToString();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options);

        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() =>
            new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: dbName)
                .Options));
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: dbName)
                .Options));

        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
        db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
        db.SaveChanges();

        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<ManualMatch>());

        return (Parts.Matching(dbFactory.Object, Parts.Rules(_mappingService.Object), _manualMatchService.Object), db);
    }
}
