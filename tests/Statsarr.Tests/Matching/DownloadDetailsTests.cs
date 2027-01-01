using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Matching;

public class DownloadDetailsTests
{
    private static readonly DateTime Day = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private static MatchedMediaEntry Season(SonarrSeriesRecord series, params bool[] monitored) => new()
    {
        IsSeasonGroup = true, SeasonNumber = 1, SonarrSeries = series,
        GroupedEntries = [.. monitored.Select((m, i) => new MatchedMediaEntry { SonarrSeries = series, SonarrEpisode = new() { Id = i + 1, EpisodeNumber = i + 1, Monitored = m, FilePath = "/tv/x.mkv" } })]
    };

    [Theory]
    [InlineData("radarr-4k", "radarr-4k")]
    [InlineData("radarr", "Radarr")]
    [InlineData("French", "Radarr · French")]
    [InlineData(null, "Radarr")]
    public void NamesTheRadarrThatHasTheMovie(string? name, string shown)
    {
        var movie = new RadarrMovieRecord { Title = "Up", FileId = 1, Monitored = true, Status = "released", WantedSince = Day, RadarrInstance = name == null ? null : new() { Name = name } };

        // What should have been there by then is there, so it says nothing.
        Assert.Equal(new DownloadDetails(true, shown, "Monitored", null, null, null, null), DownloadDetails.Of(new() { RadarrMovie = movie }));
    }

    [Theory]
    [InlineData("released", true, null, true)]
    [InlineData("released", false, null, false)]
    [InlineData("inCinemas", true, "In cinemas", false)]
    public void AMovieWithoutAFileSaysWhyOrSinceWhen(string status, bool monitored, string? why, bool wanted)
    {
        var details = DownloadDetails.Of(new() { RadarrMovie = new() { Title = "Up", Status = status, Monitored = monitored, WantedSince = Day } })!;

        Assert.Equal((false, why, wanted ? Day : null), (details.HasFile, details.Movie, details.Wanted));
    }

    [Theory]
    [InlineData(true, "Monitored", true, true)]
    [InlineData(true, "1 of 2 episodes monitored", true, false)]
    [InlineData(true, "Not monitored", false, false)]
    // The episodes keep their own setting, which then does nothing.
    [InlineData(false, "Not monitored", true, true)]
    public void ASeasonSaysWhetherSonarrLooksForItsEpisodes(bool show, string text, params bool[] episodes) =>
        Assert.Equal(text, DownloadDetails.Of(Season(new() { Title = "Show", Monitored = show, Status = "ended" }, episodes))!.Monitoring);

    [Theory]
    [InlineData("ended", true, "Ended")]
    [InlineData("continuing", true, "Continuing · next season monitored")]
    [InlineData("continuing", false, "Continuing · next season not monitored")]
    [InlineData(null, true, null)]
    public void SaysWhetherMoreOfAShowIsComing(string? status, bool next, string? text) =>
        Assert.Equal(text, DownloadDetails.Of(Season(new() { Title = "Show", Monitored = true, MonitorsNext = next, Status = status }, true))!.Show);

    [Fact]
    public void ARequestThatNoAppHasSaysSoButALooseDownloadSaysNothing()
    {
        Assert.Equal((null, Day), DownloadDetails.Of(new() { SeerRequest = new() { FulfilledAt = Day } }) is { } d ? (d.App, d.Available) : default);
        Assert.Null(DownloadDetails.Of(new() { Torrent = new() { Name = "backup" } }));
    }

    [Theory]
    [InlineData(2, "1,2,3", " · seasons 1-3")]
    [InlineData(3, null, " · declined")]
    [InlineData(1, "2", " · season 2 · pending")]
    [InlineData(5, null, "")]
    public void ARequestSaysWhatStandsInItsWay(int status, string? seasons, string rest) =>
        Assert.Equal($"Requested {FormattingHelper.FormatDay(Day)}{rest}", ActivityRequest.TextOf(new() { Status = status, RequestedSeasons = seasons, CreatedAt = Day }));
}
