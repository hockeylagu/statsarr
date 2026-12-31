using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Sync;

public class ScheduledSyncWorkerTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

    private static async Task<(bool Ran, List<string> Calls)> RunAsync(string? schedule, DateTime after, DateTime now, string root = "/data", bool scanFails = false, string? scan = "* * * * *")
    {
        var calls = new List<string>();
        var config = new Mock<IAppConfigService>();
        config.Setup(c => c.GetConfigAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppConfig { SyncSchedule = schedule, ScanSchedule = scan, RootScanFolder = root });
        var scanner = new Mock<IFileScannerService>();
        scanner.Setup(s => s.ScanFromConfigAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(() => { calls.Add("scan"); return scanFails ? Task.FromException(new IOException("offline")) : Task.CompletedTask; });
        var sync = new Mock<ISynchronizationService>();
        sync.Setup(s => s.SyncAllAsync(false, It.IsAny<IProgress<SyncProgress>?>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => { calls.Add("sync"); return new SyncResult(); });
        await using var provider = new ServiceCollection()
            .AddScoped(_ => config.Object).AddScoped(_ => scanner.Object).AddScoped(_ => sync.Object).AddScoped<ScanTiming>(_ => new Timing()).BuildServiceProvider();
        var worker = new ScheduledSyncWorker(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<ScheduledSyncWorker>.Instance);
        return (await worker.RunIfDueAsync(after, now, CancellationToken.None), calls);
    }

    [Fact]
    public async Task WhenDue_ScansThenSyncs()
    {
        var (ran, calls) = await RunAsync("* * * * *", Now.AddMinutes(-1), Now);
        Assert.True(ran);
        Assert.Equal(["scan", "sync"], calls);
    }

    private sealed class Timing(DateTime? at = null) : ScanTiming(null!, null!, null!, NullLogger<ScanTiming>.Instance)
    {
        public override Task<DateTime> AfterAsync(DateTime dueUtc, TimeZoneInfo? zone = null, CancellationToken ct = default) => Task.FromResult(at ?? dueUtc);
    }

    [Fact]
    public async Task AScanWaitsForAnotherAppAndSurvivesARestart()
    {
        var scans = 0;
        var due = SyncSchedule.Next("0 * * * *", Now)!.Value;
        var settings = new AppConfig { SyncSchedule = "", ScanSchedule = "0 * * * *", RootScanFolder = "/data", FileScannerLastSync = due.AddMinutes(-30) };
        var config = new Mock<IAppConfigService>();
        config.Setup(c => c.GetConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);
        var scanner = new Mock<IFileScannerService>();
        scanner.Setup(s => s.ScanFromConfigAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>())).Returns(() => { scans++; return Task.CompletedTask; });
        await using var provider = new ServiceCollection().AddScoped(_ => config.Object).AddScoped(_ => scanner.Object)
            .AddScoped<ScanTiming>(_ => new Timing(due.AddMinutes(20))).BuildServiceProvider();
        ScheduledSyncWorker Worker() => new(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<ScheduledSyncWorker>.Instance);

        var worker = Worker();
        Assert.False(await worker.RunIfDueAsync(due.AddMinutes(-1), due, default));
        // Restarted while it waits.
        worker = Worker();
        Assert.False(await worker.RunIfDueAsync(due.AddMinutes(9), due.AddMinutes(10), default));
        Assert.True(await worker.RunIfDueAsync(due.AddMinutes(19), due.AddMinutes(20), default));
        Assert.False(await worker.RunIfDueAsync(due.AddMinutes(20), due.AddMinutes(21), default));
        Assert.Equal(1, scans);
    }

    [Fact]
    public async Task WhenTheScanFails_StillSyncs()
    {
        var (_, calls) = await RunAsync("* * * * *", Now.AddMinutes(-1), Now, scanFails: true);
        Assert.Equal(["scan", "sync"], calls);
    }

    [Fact]
    public async Task WithoutRootFolder_OnlySyncs()
    {
        var (_, calls) = await RunAsync("* * * * *", Now.AddMinutes(-1), Now, root: "");
        Assert.Equal(["sync"], calls);
    }

    [Theory]
    [InlineData("* * * * *", "", "sync")]
    [InlineData("", "* * * * *", "scan")]
    public async Task SyncAndScan_HaveTheirOwnSchedule(string sync, string scan, string expected)
    {
        var (ran, calls) = await RunAsync(sync, Now.AddMinutes(-1), Now, scan: scan);
        Assert.True(ran);
        Assert.Equal([expected], calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("nonsense")]
    [InlineData("0 0 1 1 *")]
    public async Task WhenOffOrNotDue_DoesNothing(string? schedule)
    {
        var (ran, calls) = await RunAsync(schedule, Now.AddMinutes(-1), Now, scan: schedule);
        Assert.False(ran);
        Assert.Empty(calls);
    }

    [Fact]
    public void Schedule_UsesLocalTimeAcrossAClockChange()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Toronto");
        // 6:00 is 11:00 UTC in winter and 10:00 UTC in summer. Clocks change on March 14, 2027.
        Assert.Equal(new DateTime(2027, 3, 13, 11, 0, 0), SyncSchedule.Next(SyncSchedule.Default, new DateTime(2027, 3, 13, 0, 0, 0, DateTimeKind.Utc), zone));
        Assert.Equal(new DateTime(2027, 3, 14, 10, 0, 0), SyncSchedule.Next(SyncSchedule.Default, new DateTime(2027, 3, 13, 11, 0, 0, DateTimeKind.Utc), zone));
    }

    [Fact]
    public void Validate_AcceptsEmptyAndCronOnly()
    {
        Assert.Null(SyncSchedule.Validate(""));
        Assert.Null(SyncSchedule.Validate("0 */6 * * *"));
        Assert.NotNull(SyncSchedule.Validate("6:00"));
    }
}
