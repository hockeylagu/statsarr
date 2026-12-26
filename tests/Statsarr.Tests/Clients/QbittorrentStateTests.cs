using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Clients;

public class QbittorrentStateTests
{
    [Theory]
    [InlineData("uploading", "Seeding")]
    [InlineData("stalledUP", "Seeding (idle)")]
    [InlineData("stoppedUP", "Completed")]
    [InlineData("pausedUP", "Completed")]
    [InlineData("stoppedDL", "Stopped")]
    [InlineData("missingFiles", "Missing files")]
    [InlineData("somethingNew", "somethingNew")]
    [InlineData("", "Unknown")]
    public void Label_NamesOldAndNewStates(string state, string expected) =>
        Assert.Equal(expected, QbittorrentState.Label(state));
}
