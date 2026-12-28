using Statsarr.Data;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Matching;

public class TitleLinkTests
{
    [Fact]
    public void LinksOpenTheTitleById()
    {
        Assert.Equal("radarr?title=Lilo%20%26%20Stitch&only=11544", TitleLink.Radarr(new() { Title = "Lilo & Stitch", TmdbId = 11544 }));
        Assert.Equal("sonarr?title=Friends&only=79168", TitleLink.Sonarr(new() { Title = "Friends", TvdbId = 79168 }));
        Assert.Null(TitleLink.Radarr(null));
    }

    [Fact]
    public void PlexLinkNamesTheShowOnceAndEveryCopyOfAMovie()
    {
        MatchedMediaEntry Episode() => new() { PlexEpisode = new() { PlexKey = "e", ShowPlexKey = "10" } };
        MatchedMediaEntry Copy(string key) => new() { PlexMovie = new() { PlexKey = key } };

        Assert.Equal("media?title=Friends&only=10", TitleLink.Plex("Friends", [new() { IsSeasonGroup = true, GroupedEntries = [Episode(), Episode()] }]));
        Assert.Equal(["1", "2"], TitleLink.Parse(Uri.UnescapeDataString(TitleLink.Plex("Solo", [Copy("1"), Copy("2")])!.Split("only=")[1])));
        Assert.Null(TitleLink.Plex("Leftover", [new()]));
        Assert.Null(TitleLink.Parse(null));
    }

    [Fact]
    public void ALinkToCleanupOpensItsTitleOnly()
    {
        MatchedMediaEntry Show(string title, int id) => new() { FileName = title, IsSeasonGroup = true, SonarrSeries = new() { Title = title, TvdbId = id } };
        MatchedMediaEntry Movie(string file, int id) => new() { FileName = file, RadarrMovie = new() { Title = "Up", Year = 2009, TmdbId = id } };
        MatchedMediaEntry[] rows = [Show("Friends", 1), Show("Friends Again", 2), Movie("a.mkv", 5), Movie("b.mkv", 5)];
        string[] Opened(string? open, string? title) => [.. TitleLink.Opened(rows, r => [r], open, title).Select(r => r.FileName)];

        Assert.Equal("matching?q=Tom%20%26%20Jerry&open=tvdb%3A3", TitleLink.Cleanup("Tom & Jerry", "tvdb:3"));
        Assert.Equal(["Friends"], Opened("tvdb:1", "Friends"));
        Assert.Equal(["Friends"], Opened("friends", "friends"));
        Assert.Equal(["a.mkv", "b.mkv"], Opened("tmdb:5", "Up"));
        Assert.Equal(["b.mkv"], Opened("tmdb:5", "b.mkv"));
        Assert.Equal(["a.mkv", "b.mkv"], Opened("Up (2009)", "Up (2009)"));
        Assert.Empty(Opened("tvdb:9", "Gone"));
        rows[0].PlexEpisode = new() { ShowPlexKey = "77" };
        Assert.Equal(["Friends"], Opened("plex-show:77", "Les Amis"));
        Assert.Empty(Opened(null, "Friends"));
    }
}
