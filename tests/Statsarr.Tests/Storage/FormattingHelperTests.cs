using Statsarr.Helpers;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Storage;

public class FormattingHelperTests
{
    [Theory]
    [InlineData(1023L, 1023, "B")]
    [InlineData(1024L, 1, "KiB")]
    [InlineData(1_000_000_000L, 953.67, "MiB")]
    [InlineData(1L << 30, 1, "GiB")]
    [InlineData(47_993_732_796_416L, 43.65, "TiB")]
    public void FormatSize_UsesBinaryMathWithBinaryLabels(long bytes, double value, string unit) =>
        Assert.Equal($"{value:N2}\u00A0{unit}", FormattingHelper.FormatSize(bytes));

    [Theory]
    [InlineData("2025-04-10", "2025-04-17", "Apr 2025")]
    [InlineData("2025-01-10", "2025-04-17", "Jan – Apr 2025")]
    [InlineData("2024-12-10", "2025-04-17", "Dec 2024 – Apr 2025")]
    public void FormatPeriodNamesEachMonthAndYearOnce(string first, string last, string expected) =>
        Assert.Equal(expected, FormattingHelper.FormatPeriod(DateTime.Parse(first).ToUniversalTime(), DateTime.Parse(last).ToUniversalTime()));

    [Fact]
    public void FormatDate_FormatsUtcTimestampInLocalTime()
    {
        var utc = new DateTime(2026, 6, 15, 14, 30, 0, DateTimeKind.Utc);

        Assert.Equal(utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), FormattingHelper.FormatDate(utc));
    }

    [Theory]
    [InlineData(0.5, "0 days")]
    [InlineData(1, "1 day")]
    [InlineData(59.9, "59 days")]
    [InlineData(60, "2 months")]
    [InlineData(365, "12 months")]
    [InlineData(729, "24 months")]
    [InlineData(730, "2 years")]
    [InlineData(1209, "3 years")]
    public void LongTimesAreInMonthsAndYears(double days, string text) => Assert.Equal(text, FormattingHelper.FormatDays(days));

    [Fact]
    public void DescribeForecast_CoversStaleProjectedWarmupAndFlatStates()
    {
        VolumeSpaceInfo Volume(bool stale, int daysCount, double? growth, int? daysRemaining) =>
            new("/media", "Media", 1000, 500, "Radarr", stale ? DateTime.UtcNow.AddDays(-5) : DateTime.UtcNow, daysCount, growth, daysRemaining);

        Assert.Equal("Reading overdue, forecast paused", FormattingHelper.DescribeForecast(Volume(true, 30, 1024, 10)));
        Assert.Contains("Full in about 12 days at 1.00\u00A0GiB per day", FormattingHelper.DescribeForecast(Volume(false, 30, 1L << 30, 12)));
        Assert.Null(FormattingHelper.DescribeForecast(Volume(false, 20, null, null)));
        Assert.Equal("No growth over the last 30 readings", FormattingHelper.DescribeForecast(Volume(false, 30, 0, null)));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("192.168.2.10:8181", true)]
    [InlineData("radarr.local:7878", true)]
    [InlineData("http://localhost:7878", true)]
    [InlineData("https://seer.example.com/app", true)]
    [InlineData("ftp://192.168.2.10", false)]
    [InlineData("http://", false)]
    [InlineData("not a valid host:abc:def", false)]
    public void ServiceUrl_Validate_AcceptsValidUrlsAndBareHostsOnly(string? input, bool expectedValid)
    {
        var error = ServiceUrl.Validate(input);
        Assert.Equal(expectedValid, error == null);
    }

    [Theory]
    [InlineData("Episode 5", 5)]
    [InlineData("Episodes 1, 3", 3, 1)]
    [InlineData("Episodes 1–3, 5", 1, 2, 3, 5, 5)]
    public void Episodes_JoinsNumbersInARow(string text, params int[] numbers) => Assert.Equal(text, FormattingHelper.Episodes(numbers));
}
