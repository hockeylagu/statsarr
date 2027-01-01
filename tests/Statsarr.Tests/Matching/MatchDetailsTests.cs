using Statsarr.Data;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Matching;

public class MatchDetailsTests
{
    private static MatchReason Reason(string link, MatchMethod method) => new(link, method, "");

    private static List<(string, string)> Ids(MatchDetails details) => [.. details.Ids.Select(i => (i.Name, i.Id))];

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
        Assert.Equal([("TMDB", "12"), ("IMDb", "tt34")], Ids(details));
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
        Assert.Equal([("TMDB", "8"), ("TVDB", "7"), ("IMDb", "tt9")], Ids(details));
    }

    [Fact]
    public void PointsOutAnIdThatTheAppsDoNotAgreeOn()
    {
        var show = MatchDetails.Of(new() { SonarrSeries = new() { Title = "Show", TvdbId = 7 }, PlexShowTvdbId = 5 }, null);
        var movie = MatchDetails.Of(new() { RadarrMovie = new() { Title = "Up", TmdbId = 1 }, PlexMovie = new() { TmdbId = 2 } }, null);

        Assert.Equal(("TVDB", "TMDB"), (show.Conflict, movie.Conflict));
        Assert.Equal([("TVDB in Plex", "5"), ("TVDB in Sonarr", "7")], Ids(show));
        Assert.Equal([("TMDB in Plex", "2"), ("TMDB in Radarr", "1")], Ids(movie));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public void AnIdThatOneAppDoesNotKnowIsNoConflict(int? inPlex)
    {
        var details = MatchDetails.Of(new() { RadarrMovie = new() { Title = "Up", TmdbId = 1 }, PlexMovie = new() { TmdbId = inPlex } }, null);

        Assert.Equal((null, ("TMDB", "1")), (details.Conflict, Assert.Single(Ids(details))));
    }

    [Fact]
    public void AShowThatIsNotInPlexHasTheIdsOfItsRequest()
    {
        var details = MatchDetails.Of(new() { SonarrSeries = new() { Title = "Show", TvdbId = 7 }, SeerRequest = new() { TmdbId = 8, TvdbId = 7 } }, null);

        Assert.Equal([("TMDB", "8"), ("TVDB", "7")], Ids(details));
    }

    [Fact]
    public void AnIdOpensItsPageForAMovieOrAShow()
    {
        var movie = MatchDetails.Of(new() { PlexMovie = new() { TmdbId = 12, ImdbId = "tt34" } }, null);
        var show = MatchDetails.Of(new() { SonarrSeries = new() { Title = "Show", TvdbId = 7 } }, new() { TmdbId = 8, TvdbId = 7 });
        var wanted = MatchDetails.Of(new() { SeerRequest = new() { TmdbId = 9, MediaType = "movie" } }, null);

        Assert.Equal(["https://www.themoviedb.org/movie/12", "https://www.imdb.com/title/tt34/"], movie.Ids.Select(i => i.Url));
        Assert.Equal(["https://www.themoviedb.org/tv/8", "https://www.thetvdb.com/dereferrer/series/7"], show.Ids.Select(i => i.Url));
        Assert.Equal("https://www.themoviedb.org/movie/9", Assert.Single(wanted.Ids).Url);
    }
}
