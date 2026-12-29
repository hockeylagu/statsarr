using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Statsarr.Helpers;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Sync;

public class SyncFailureTests
{
    public static TheoryData<Exception, string> Reasons => new()
    {
        { new HttpRequestException("x", null, HttpStatusCode.Unauthorized), "Radarr refused the API key." },
        { new HttpRequestException("x", null, HttpStatusCode.NotFound), "nas:7878 answers, but it is not Radarr. Check the URL." },
        { new JsonException("'<' is an invalid start of a value"), "nas:7878 answers, but it is not Radarr. Check the URL." },
        { new HttpRequestException("x", null, HttpStatusCode.BadGateway), "Radarr has a problem of its own (error 502)." },
        { new HttpRequestException(HttpRequestError.NameResolutionError, "x"), "Can't find nas:7878. Check the URL." },
        { new HttpRequestException(HttpRequestError.ConnectionError, "x"), "Can't reach Radarr at nas:7878. Check that it runs, and the URL." },
        { new TaskCanceledException("x", new TimeoutException()), "Radarr did not answer in time." },
        { new InvalidDataException("Radarr returned no movies. Existing data was kept."), "Radarr returned no movies. Existing data was kept." },
        { new InvalidOperationException("The instance of entity type 'RadarrMovieRecord' cannot be tracked"), "Something went wrong in Statsarr. The logs say what." },
        { new DbUpdateException("SQLite Error 5"), "Something went wrong in Statsarr. The logs say what." },
        { new InvalidOperationException("Tautulli API returned error: Invalid apikey"), "Something went wrong in Statsarr. The logs say what." }
    };

    [Theory, MemberData(nameof(Reasons))]
    public void SaysWhatIsWrong(Exception ex, string expected) =>
        Assert.Equal(expected, SyncFailure.Describe(ex, "Radarr", "http://nas:7878/radarr", inContainer: false));

    [Fact]
    public void ARefusedTautulliKeyIsNamedAsOne() =>
        Assert.Equal("Tautulli refused the API key.", SyncFailure.Describe(new InvalidOperationException("Tautulli API returned error: Invalid apikey"), "Tautulli"));

    [Theory]
    [InlineData("http://localhost:7878", true, true)]
    [InlineData("127.0.0.1:7878", true, true)]
    [InlineData("http://nas:7878", true, false)]
    [InlineData("http://localhost:7878", false, false)]
    public void ExplainsLocalhostInDocker(string url, bool inContainer, bool explains) =>
        Assert.Equal(explains, SyncFailure.Describe(new HttpRequestException("x"), "Radarr", url, inContainer).Contains("In Docker"));

    [Fact]
    public void NeverRepeatsALoginOrAKey()
    {
        foreach (var ex in Reasons.Select(r => (Exception)r[0]))
        {
            var text = SyncFailure.Describe(ex, "Radarr", "http://admin:secret@nas:7878/?apikey=abc123");
            Assert.DoesNotContain("secret", text);
            Assert.DoesNotContain("abc123", text);
        }
    }

    [Fact]
    public void AReasonFromAnOlderVersionIsNotShownAsCode()
    {
        Assert.Null(SyncFailure.Readable(null));
        Assert.DoesNotContain("Exception", SyncFailure.Readable("HttpRequestException"));
        Assert.Equal("Radarr refused the API key.", SyncFailure.Readable("Radarr refused the API key."));
    }

    [Fact]
    public void NamesEveryAppThatNeedsAttentionOnce()
    {
        var old = DateTime.UtcNow.AddDays(-9);
        var health = new ServiceHealthSummary(
        [
            new("Plex", "plex", SourceHealthState.Healthy, DateTime.UtcNow, null, null),
            new("Radarr (4K)", "radarr", SourceHealthState.Failed, old, old, "Radarr refused the API key."),
            new("Seer", "seer", SourceHealthState.Overdue, old, old, null),
            new("Files", "general", SourceHealthState.Overdue, old, null, null),
            new("Sonarr (a)", "sonarr", SourceHealthState.Overdue, old, null, null),
            new("Sonarr (b)", "sonarr", SourceHealthState.Overdue, old, null, null),
            new("qBittorrent (main)", "qbittorrent", SourceHealthState.NeverSynced, null, null, null),
            new("Radarr (old)", "radarr", SourceHealthState.Failed, old, old, ServiceHealthItem.SignInRequired)
        ], 1, 8, true, "Viewing history unavailable.");

        Assert.Equal(
        [
            ("Radarr (old): Sign in again", "radarr"),
            ("Radarr (4K): Radarr refused the API key.", "radarr"),
            ("4 of 8 sources out of date: Seer, Files, Sonarr (a), Sonarr (b)", "seer"),
            ("1 of 8 sources never synced: qBittorrent (main)", "qbittorrent"),
            ("Viewing history unavailable.", "tautulli")
        ], health.Alerts);
    }
}
