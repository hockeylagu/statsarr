using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Clients;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Clients;

public class QbittorrentClientTests
{
    [Theory]
    [InlineData("Ok.")]
    [InlineData("Fails.")]
    public async Task LoginAsync_AsksForANewerVersionWhenTheAnswerIsTheOldOne(string body)
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/plain")
        }));
        var client = new QbittorrentClient(new HttpClient(handler), NullLogger<QbittorrentClient>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.LoginAsync("http://localhost:8080", "admin", "secret"));

        Assert.Contains("5.2", error.Message);
    }

    [Fact]
    public async Task LoginAsync_ReturnsTheSessionCookie()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NoContent);
            response.Headers.Add("Set-Cookie", "QBT_SID_8080=abc/1+2==; HttpOnly; path=/");
            return Task.FromResult(response);
        });
        var client = new QbittorrentClient(new HttpClient(handler), NullLogger<QbittorrentClient>.Instance);

        Assert.Equal("QBT_SID_8080=abc/1+2==", await client.LoginAsync("http://localhost:8080/qbit/", "admin", "secret"));
        Assert.Equal("/qbit/api/v2/auth/login", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal("http://localhost:8080", Assert.Single(handler.LastRequest.Headers.GetValues("Origin")));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "refused")]
    [InlineData(HttpStatusCode.Forbidden, "too many failed logins")]
    public async Task LoginAsync_GivesTheReason(HttpStatusCode status, string reason)
    {
        var client = new QbittorrentClient(new HttpClient(StubHttpMessageHandler.Status(status)), NullLogger<QbittorrentClient>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.LoginAsync("http://localhost:8080", "admin", "wrong"));

        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public async Task LoginAsync_AnonymousMode_ChecksWebApiVersion()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("2.9.3", Encoding.UTF8, "text/plain")
        }));

        var client = new QbittorrentClient(new HttpClient(handler), NullLogger<QbittorrentClient>.Instance);

        var token = await client.LoginAsync("http://localhost:8080", "", "");

        Assert.Empty(token);
        Assert.Equal("/api/v2/app/webapiVersion", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetTorrentsAsync_AttachesSidCookieOnlyWhenAuthenticated()
    {
        var handler = StubHttpMessageHandler.Json("[]");
        var client = new QbittorrentClient(new HttpClient(handler), NullLogger<QbittorrentClient>.Instance);

        await client.GetTorrentsAsync("http://localhost:8080", "QBT_SID_8080=my-sid");
        Assert.True(handler.LastRequest!.Headers.TryGetValues("Cookie", out var cookieValues));
        Assert.Equal("QBT_SID_8080=my-sid", Assert.Single(cookieValues));

        await client.GetTorrentsAsync("http://localhost:8080", "");
        Assert.False(handler.LastRequest!.Headers.Contains("Cookie"));
    }
}
