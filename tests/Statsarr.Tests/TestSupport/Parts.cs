using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.TestSupport;

/// <summary>Makes services for tests that only care about some of their parts.</summary>
internal static class Parts
{
    public static DeletionRuleService Rules(IUserMappingService users, DeletionRuleOptions? options = null, IRetentionPolicyService? policies = null,
        IAppConfigService? config = null, IServiceHealthService? health = null, IDbContextFactory<AppDbContext>? factory = null) =>
        new(users, options ?? new(), policies ?? NoChoices(), config ?? FreshPlays(), health ?? Healthy(),
            Verifier(factory ?? TestDbContextFactory.CreateInMemory()));

    public static DashboardInsights Insights(IDbContextFactory<AppDbContext> factory, IServiceHealthService? health = null) =>
        new(factory, health ?? Mock.Of<IServiceHealthService>(), new(factory), new(factory));

    private static AllocationVerifier Verifier(IDbContextFactory<AppDbContext> factory) => new(factory, new(factory));

    public static MediaMatchingService Matching(IDbContextFactory<AppDbContext> factory, IDeletionRuleService rules, IManualMatchService byHand,
        IMatchStore? store = null, IServiceHealthService? health = null, CleanupHistory? cleanups = null)
    {
        store ??= new NoStore();
        return new(
            new PlexService(Mock.Of<IPlexClient>(), factory, NullLogger<PlexService>.Instance, store),
            new QbittorrentService(Mock.Of<IQbittorrentClient>(), factory, NullLogger<QbittorrentService>.Instance, store),
            new RadarrService(Mock.Of<IRadarrClient>(), factory, NullLogger<RadarrService>.Instance, store),
            new SonarrService(Mock.Of<ISonarrClient>(), factory, NullLogger<SonarrService>.Instance, store),
            new TautulliService(Mock.Of<ITautulliClient>(), factory, NullLogger<TautulliService>.Instance, store),
            new SeerService(Mock.Of<ISeerClient>(), factory, NullLogger<SeerService>.Instance, store),
            rules, byHand, NullLogger<MediaMatchingService>.Instance, store, health ?? Healthy(), new AllocationVerifier(factory, new(factory)),
            cleanups ?? new CleanupHistory(factory, new(factory), NullLogger<CleanupHistory>.Instance), new GoneFiles(factory));
    }

    public static SynchronizationService Sync(IPlexService? plex = null, IRadarrService? radarr = null, ISonarrService? sonarr = null, ITautulliService? tautulli = null,
        ISeerService? seer = null, IQbittorrentService? qbittorrent = null, ILogger<SynchronizationService>? log = null, IMediaMatchingService? matching = null,
        IFileScannerService? scanner = null, SyncMonitor? monitor = null, IDbContextFactory<AppDbContext>? factory = null, GoneFiles? gone = null, FileWatcher? watcher = null)
    {
        factory ??= TestDbContextFactory.CreateSqlite();
        return new(plex ?? Mock.Of<IPlexService>(), radarr ?? Mock.Of<IRadarrService>(), sonarr ?? Mock.Of<ISonarrService>(), qbittorrent ?? Mock.Of<IQbittorrentService>(),
            tautulli ?? Mock.Of<ITautulliService>(), seer ?? Mock.Of<ISeerService>(), log ?? NullLogger<SynchronizationService>.Instance, new NoStore(),
            Mock.Of<IStorageVolumeService>(), matching ?? Mock.Of<IMediaMatchingService>(), scanner ?? Mock.Of<IFileScannerService>(), monitor ?? Monitor(), factory,
            gone ?? new GoneFiles(factory), watcher ?? new FileWatcher(Mock.Of<IServiceScopeFactory>(), NullLogger<FileWatcher>.Instance));
    }

    public static FileScannerService Scanner(IServiceProvider provider) =>
        new(NullLogger<FileScannerService>.Instance, provider.GetRequiredService<IServiceScopeFactory>(), new NoStore(), Monitor());

    public static RetentionPolicyService Policies(IDbContextFactory<AppDbContext> factory, IMatchStore? store = null, ILogger<RetentionPolicyService>? log = null) =>
        new(factory, store ?? new NoStore(), log ?? NullLogger<RetentionPolicyService>.Instance);

    private static SyncMonitor Monitor() => new(NullLogger<SyncMonitor>.Instance);

    private static IRetentionPolicyService NoChoices()
    {
        var policies = new Mock<IRetentionPolicyService>();
        policies.Setup(p => p.GetPoliciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        return policies.Object;
    }

    private static IAppConfigService FreshPlays()
    {
        var config = new Mock<IAppConfigService>();
        config.Setup(c => c.GetConfigAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new AppConfig { Id = 1, TautulliUrl = "http://tautulli", TautulliApiKey = "key", HistoryImported = true, TautulliLastSync = DateTime.UtcNow });
        return config.Object;
    }

    private static IServiceHealthService Healthy()
    {
        var health = new Mock<IServiceHealthService>();
        health.Setup(h => h.GetHealthSummaryAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ServiceHealthSummary([], 0, 0, false, null));
        return health.Object;
    }
}

/// <summary>Remembers no titles, so each read calculates them all.</summary>
internal sealed class NoStore : IMatchStore
{
    public void MarkStale() { }
    public Task MarkStaleAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SaveChoiceAsync(AppDbContext db, IReadOnlyCollection<string>? keys, CancellationToken ct = default) => db.SaveChangesAsync(ct);
    public Task SaveLinksAsync(AppDbContext db, CancellationToken ct = default) => db.SaveChangesAsync(ct);
    public Task<MatchState> GetStateAsync(CancellationToken ct = default) => Task.FromResult(new MatchState(true, null, null, null, 0, 0, []));
    public Task SaveAsync(List<MatchedMediaEntry> entries, MatchState state, CancellationToken ct = default) => Task.CompletedTask;
    public Task SaveScoresAsync(List<MatchedMediaEntry> entries, MatchState state, bool all, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<int[]> FindGroupsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<List<TitleSummary>> LoadTopLevelAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<List<LibraryTitle>> LoadLibraryAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<List<MatchedMediaEntry>> LoadHydratedAsync(int[]? groups = null, CancellationToken ct = default) => throw new NotSupportedException();
}
