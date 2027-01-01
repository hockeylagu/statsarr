using Statsarr.Data;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Matching;

public class MatchDetailsTests
{
    private static MatchReason Reason(string link, MatchMethod method) => new(link, method, "");

    [Fact]
    public void AMovieSaysWhatLinkedItsAppsAndItsIds()
    {
        var details = MatchDetails.Of(new()
        {
            PlexMovie = new() { TmdbId = 12, ImdbId = "tt34" }, RadarrMovie = new() { Title = "Up", TmdbId = 12 },
            // How many torrents it has is in their own box.
            MatchReasons = [Reason("Plex↔Radarr", MatchMethod.ExactFilename), Reason("qBit↔Radarr", MatchMethod.DownloadHash), Reason("qBit", MatchMethod.CrossSeed)]
        }, null);

        Assert.Equal([("Plex and Radarr", "Same file name"), ("qBittorrent and Radarr", "Download ID in Radarr")], details.Links);
        Assert.Equal([("TMDB", "12"), ("IMDb", "tt34")], details.Ids);
        Assert.Null(details.Conflict);
    }

    [Fact]
    public void ASeasonJoinsWhatLinkedItsFiles()
    {
        var details = MatchDetails.Of(new()
        {
            IsSeasonGroup = true, SonarrSeries = new() { Title = "Show", TvdbId = 7 }, PlexShowTvdbId = 7,
            GroupedEntries = [new() { IsManualMatch = true }, new(), new()],
            MatchReasons = [Reason("Plex↔Sonarr", MatchMethod.ExactFilename), Reason("Plex↔Sonarr", MatchMethod.ExternalId), Reason("Manual", MatchMethod.Manual), Reason("qBit", MatchMethod.SharedFile)]
        }, new() { TmdbId = 8, TvdbId = 7, ImdbId = "tt9" });

        Assert.Equal([("Plex and Sonarr", "Same file name, same TVDB ID"), ("qBittorrent", "Same file on disk"), ("Fixed by hand", "1 of 3 files")], details.Links);
        Assert.Equal([("TMDB", "8"), ("TVDB", "7"), ("IMDb", "tt9")], details.Ids);
    }

    [Fact]
    public void PointsOutAnIdThatTheAppsDoNotAgreeOn()
    {
        var show = MatchDetails.Of(new() { SonarrSeries = new() { Title = "Show", TvdbId = 7 }, PlexShowTvdbId = 5 }, null);
        var movie = MatchDetails.Of(new() { RadarrMovie = new() { Title = "Up", TmdbId = 1 }, PlexMovie = new() { TmdbId = 2 } }, null);

        Assert.Equal(("TVDB", ("TVDB", "5 in Plex, 7 in Sonarr")), (show.Conflict, Assert.Single(show.Ids)));
        Assert.Equal(("TMDB", ("TMDB", "2 in Plex, 1 in Radarr")), (movie.Conflict, Assert.Single(movie.Ids)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public void AnIdThatOneAppDoesNotKnowIsNoConflict(int? inPlex)
    {
        var details = MatchDetails.Of(new() { RadarrMovie = new() { Title = "Up", TmdbId = 1 }, PlexMovie = new() { TmdbId = inPlex } }, null);

        Assert.Equal((null, ("TMDB", "1")), (details.Conflict, Assert.Single(details.Ids)));
    }

    [Fact]
    public void AShowThatIsNotInPlexHasTheIdsOfItsRequest()
    {
        var details = MatchDetails.Of(new() { SonarrSeries = new() { Title = "Show", TvdbId = 7 }, SeerRequest = new() { TmdbId = 8, TvdbId = 7 } }, null);

        Assert.Equal([("TMDB", "8"), ("TVDB", "7")], details.Ids);
    }
}
