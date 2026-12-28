using Statsarr.Data;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Matching;

public class TorrentSelectionTests
{
    [Fact]
    public void TheLinkFindsTheTorrentsOfTheTitleOnEveryInstance()
    {
        TorrentRecord Torrent(char hash, int instance) => new() { Hash = new string(hash, 40), QbittorrentInstanceId = instance };
        var href = TorrentSelection.Href("Law & Order", [Torrent('a', 1), Torrent('a', 2), Torrent('b', 1)]);

        Assert.Equal("qbit?title=Law%20%26%20Order&torrents=aaaaaaaaaaaa,bbbbbbbbbbbb", href);
        var selection = TorrentSelection.Parse("AAAAAAAAAAAA,bbbbbbbbbbbb");
        Assert.True(TorrentSelection.Includes(selection, Torrent('a', 2)));
        Assert.False(TorrentSelection.Includes(selection, Torrent('c', 1)));
        Assert.True(TorrentSelection.Includes(TorrentSelection.Parse(""), Torrent('c', 1)));
    }
}
