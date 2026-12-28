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
}
