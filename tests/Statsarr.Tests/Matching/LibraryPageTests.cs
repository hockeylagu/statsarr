using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;
using MudBlazor.Services;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

public sealed class LibraryPageTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    private const string NoTitles = "No media to match yet", NoFiles = "Nothing found";

    /// <summary>Another list can be chosen while the first one still loads.</summary>
    [Theory]
    [InlineData("unknown-files", null, NoTitles)]
    [InlineData("unknown-files", "recommended", NoTitles)]
    [InlineData("unknown-files", "recycle-bin", NoFiles)]
    [InlineData(null, "recycle-bin", NoFiles)]
    [InlineData("recommended", "watched-next", NoTitles)]
    // The first one can't be loaded, which says nothing about the other.
    [InlineData("unknown-files", null, NoTitles, true)]
    public async Task ShowsTheListThatWasChosenLast(string? first, string? then, string expected, bool fails = false)
    {
        // The page loads several things at once.
        using var factory = TestDbContextFactory.CreateSqliteFile(_file);
        var gate = new Gate(factory, fails);
        var titles = new Mock<IMediaMatchingService>();
        titles.Setup(m => m.GetLibraryAsync(It.IsAny<CancellationToken>())).Returns(async () => { await gate.Open.Task; return []; });
        titles.Setup(m => m.LoadTitlesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var policies = new Mock<IRetentionPolicyService>();
        policies.Setup(p => p.GetPoliciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var config = new Mock<IAppConfigService>();
        config.Setup(c => c.GetConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppConfig());
        var address = new Address(first);
        await using var services = new ServiceCollection().AddLogging().AddMudServices().AddSupplyValueFromQueryProvider()
            .AddSingleton(Mock.Of<IJSRuntime>()).AddSingleton<NavigationManager>(address).AddSingleton<IDbContextFactory<AppDbContext>>(gate)
            .AddSingleton(titles.Object).AddSingleton(policies.Object).AddSingleton(Mock.Of<ISynchronizationService>()).AddSingleton(config.Object)
            .AddSingleton(Mock.Of<IServiceHealthService>()).AddSingleton(Mock.Of<IQbittorrentClient>()).AddSingleton(Mock.Of<IFileScannerService>())
            .AddSingleton(Mock.Of<IUserMappingService>()).AddSingleton<SyncMonitor>().AddSingleton<AppPaths>().AddSingleton(new Statsarr.Models.DeletionRuleOptions()).AddScoped<Decisions>().AddScoped<MissingFiles>().AddScoped<FileOrigins>().AddScoped<RequestInsights>().AddScoped<NextSeasons>().AddScoped<DashboardInsights>().AddScoped<UnknownFiles>().AddScoped<LibraryLists>().AddScoped<AppLinkService>().AddScoped<HardlinkMaker>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await using var renderer = new Drawing(scope.ServiceProvider);

        var page = await renderer.Dispatcher.InvokeAsync(() => renderer.BeginRenderingComponent(typeof(Statsarr.Components.Pages.Matching), ParameterView.Empty));
        // Nothing can finish before the gate opens.
        await Task.Delay(50);
        await renderer.Dispatcher.InvokeAsync(() => address.Go(then));
        gate.Open.SetResult();

        var html = "";
        for (var i = 0; i < 100 && !html.Contains(expected); i++)
        {
            await Task.Delay(50);
            html = await renderer.Dispatcher.InvokeAsync(page.ToHtmlString);
        }
        Assert.Contains(expected, html);
        Assert.DoesNotContain("role=\"progressbar\"", html);
    }

    private sealed class Drawing(IServiceProvider services) : StaticHtmlRenderer(services, services.GetRequiredService<ILoggerFactory>())
    {
        protected override IComponent ResolveComponentForRenderMode(Type componentType, int? parentComponentId, IComponentActivator componentActivator, IComponentRenderMode renderMode) =>
            componentActivator.CreateInstance(componentType);
    }

    private sealed class Address : NavigationManager
    {
        private const string Root = "http://localhost/";
        public Address(string? group) => Initialize(Root, UriOf(group));
        private static string UriOf(string? group) => $"{Root}matching{(group == null ? "" : $"?group={group}")}";

        public void Go(string? group)
        {
            Uri = UriOf(group);
            NotifyLocationChanged(false);
        }
    }

    /// <summary>Holds what is loaded until the test opens it.</summary>
    private sealed class Gate(IDbContextFactory<AppDbContext> factory, bool fails) : IDbContextFactory<AppDbContext>
    {
        public readonly TaskCompletionSource Open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AppDbContext CreateDbContext() => factory.CreateDbContext();
        public async Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
        {
            await Open.Task;
            if (fails) throw new IOException("The disk is full");
            return factory.CreateDbContext();
        }
    }
}
