using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;
using MudBlazor.Services;
using Statsarr.Components.Shared;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Sync;

public class SyncStatusTests
{
    [Fact]
    public async Task ShowsOneBar_WhateverRuns()
    {
        var monitor = new SyncMonitor(NullLogger<SyncMonitor>.Instance);
        await using var services = new ServiceCollection().AddLogging().AddMudServices().AddSingleton(Mock.Of<IJSRuntime>()).AddSingleton(monitor).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        Task<string> DrawAsync<T>() where T : IComponent => renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>()).ToHtmlString());
        static int Bars(string html) => html.Split("role=\"progressbar\"").Length - 1;

        Assert.Equal((0, 1), (Bars(await DrawAsync<SyncStatus>()), Bars(await DrawAsync<LoadingBar>())));

        var release = new TaskCompletionSource();
        Task Start(string name, string operation, TaskCompletionSource started) => monitor.RunAsync(name, null, async run =>
        {
            run.Report(new SyncProgress { Operation = operation });
            started.SetResult();
            await release.Task;
            return null;
        });
        var (first, second) = (new TaskCompletionSource(), new TaskCompletionSource());
        var sync = Start("Sync all", "Syncing Plex", first);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var scan = Start("File scan", "Scanning files", second);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var html = await DrawAsync<SyncStatus>();
        Assert.Equal((1, 0), (Bars(html), Bars(await DrawAsync<LoadingBar>())));
        Assert.Contains("Syncing Plex", html);
        Assert.Contains("Also: Scanning files", html);

        release.SetResult();
        await Task.WhenAll(sync, scan);
        Assert.Equal((0, 1), (Bars(await DrawAsync<SyncStatus>()), Bars(await DrawAsync<LoadingBar>())));
    }
}
