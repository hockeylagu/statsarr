using Moq;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Statsarr.Tests.Matching;

public class ManualMatchServiceTests
{
    private DbContextOptions<AppDbContext> _options;

    public ManualMatchServiceTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
    }

    private AppDbContext CreateContext() => new AppDbContext(_options);

    [Fact]
    public async Task SaveManualMatchAsync_NewMatch_SavesInstanceIds()
    {
        // Arrange
        var dbContextFactoryMock = new Mock<IDbContextFactory<AppDbContext>>();
        dbContextFactoryMock.Setup(f => f.CreateDbContext()).Returns(CreateContext());
        dbContextFactoryMock.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateContext());
        var loggerMock = new Mock<ILogger<ManualMatchService>>();
        var service = new ManualMatchService(dbContextFactoryMock.Object, loggerMock.Object, new NoStore());
        var match = new ManualMatch 
        { 
            FileName = "test.mkv", 
            RadarrInstanceId = 1, 
            SonarrInstanceId = 2,
            SonarrEpisodeId = 10,
            SonarrEpisodeId2 = 11
        };

        // Act
        await service.SaveManualMatchAsync(match);

        // Assert
        using var context = CreateContext();
        var saved = await context.ManualMatches.FirstOrDefaultAsync(m => m.FileName == "test.mkv");
        Assert.NotNull(saved);
        Assert.Equal(1, saved.RadarrInstanceId);
        Assert.Equal(2, saved.SonarrInstanceId);
        Assert.Equal(10, saved.SonarrEpisodeId);
        Assert.Equal(11, saved.SonarrEpisodeId2);
    }

    [Fact]
    public async Task SaveManualMatchAsync_UpdateMatch_UpdatesInstanceIds()
    {
        // Arrange
        using (var context = CreateContext())
        {
            context.ManualMatches.Add(new ManualMatch { FileName = "test.mkv", RadarrInstanceId = 1, SonarrInstanceId = 1 });
            await context.SaveChangesAsync();
        }

        var dbContextFactoryMock = new Mock<IDbContextFactory<AppDbContext>>();
        dbContextFactoryMock.Setup(f => f.CreateDbContext()).Returns(CreateContext());
        dbContextFactoryMock.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateContext());
        var loggerMock = new Mock<ILogger<ManualMatchService>>();
        var service = new ManualMatchService(dbContextFactoryMock.Object, loggerMock.Object, new NoStore());
        
        var updatedMatch = new ManualMatch 
        { 
            FileName = "test.mkv", 
            RadarrInstanceId = 5, 
            SonarrInstanceId = 6,
            SonarrEpisodeId = 20,
            SonarrEpisodeId2 = 21
        };

        // Act
        await service.SaveManualMatchAsync(updatedMatch);

        // Assert
        using var assertContext = CreateContext();
        var saved = await assertContext.ManualMatches.FirstOrDefaultAsync(m => m.FileName == "test.mkv");
        Assert.NotNull(saved);
        Assert.Equal(5, saved.RadarrInstanceId);
        Assert.Equal(6, saved.SonarrInstanceId);
        Assert.Equal(20, saved.SonarrEpisodeId);
        Assert.Equal(21, saved.SonarrEpisodeId2);
    }

    [Fact]
    public async Task TheLogSaysWhatAFileWasMatchedWith()
    {
        using var factory = TestSupport.TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "TV", Url = "http://s", ApiKey = "k" });
            db.SonarrSeriesRecords.Add(new SonarrSeriesRecord
            {
                SonarrInstanceId = 1, SonarrSeriesId = 4, Title = "Friends",
                EpisodeRecords = [new() { SonarrEpisodeId = 10, SeriesId = 4, SeasonNumber = 1, EpisodeNumber = 2 }]
            });
            await db.SaveChangesAsync();
        }
        var log = new TestSupport.LogLines<ManualMatchService>();
        await new ManualMatchService(factory, log, new NoStore()).SaveManualMatchAsync(new ManualMatch { FileName = "a.mkv", SonarrInstanceId = 1, SonarrSeriesId = 4, SonarrEpisodeId = 10, TorrentHash = "abc" });
        Assert.Equal(["Matched by hand: a.mkv with Sonarr Friends S01E02, qBittorrent abc"], log);
    }
}
