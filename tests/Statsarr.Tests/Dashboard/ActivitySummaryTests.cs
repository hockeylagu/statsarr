using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;
using MudBlazor.Services;
using Statsarr.Components.Dashboard;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Dashboard;

public class ActivitySummaryTests
{
    /// <summary>The card has the buttons to choose the period, so an empty period must not hide it.</summary>
    [Theory]
    [InlineData(30, true, true)]
    [InlineData(7, true, false)]
    [InlineData(30, false, false)]
    public async Task KeepsThePeriodsWhenNothingWasCleanedUpInThisOne(int days, bool cleaned, bool counted)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        await using var services = new ServiceCollection().AddLogging().AddMudServices().AddSingleton(Mock.Of<IJSRuntime>())
            .AddSingleton(new DashboardInsights(factory, Mock.Of<IServiceHealthService>())).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var none = new Usage(0, 0, 0, 0, 0, 0);
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(ActivitySummary.Value)] = new Activity(none, none, null, false, false, [], [], [], []),
            [nameof(ActivitySummary.Cleaned)] = cleaned ? new List<CleanedTitle> { new("Up", 0, null, DateTime.UtcNow.AddDays(-20), 100, CleanedState.Freed) } : [],
            [nameof(ActivitySummary.Days)] = days
        });

        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<ActivitySummary>(parameters)).ToHtmlString());

        Assert.Equal(cleaned, html.Contains("aria-label=\"Period\""));
        // Its number is only there for a period that has some.
        Assert.Equal(counted, html.Contains("1 title"));
    }
}
