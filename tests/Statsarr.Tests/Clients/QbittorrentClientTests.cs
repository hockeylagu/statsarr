using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Clients;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Clients;

public class QbittorrentClientTests
{
    [Fact]
    public async Task LoginAsync_ExtractsSidCookieOnSuccessfulLogin()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("Ok.", Encoding.UTF8, "text/plain")
            };
            response.Headers.Add("Set-Cookie", "SID=abc123xyz; HttpOnly; path=/; SameSite=Strict");
            return Task.FromResult(response);
        });

        var client = new QbittorrentClient(new HttpClient(handler), NullLogger<QbittorrentClient>.Instance);

        var sid = await client.LoginAsync("http://localhost:8080", "admin", "secret");

        Assert.Equal("abc123xyz", sid);
        Assert.Equal("/api/v2/auth/login", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task LoginAsync_ReturnsNullWhenCredentialsRejected()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("Fails.", Encoding.UTF8, "text/plain")
        }));

        var client = new QbittorrentClient(new HttpClient(handler), NullLogger<QbittorrentClient>.Instance);

        var sid = await client.LoginAsync("http://localhost:8080", "admin", "wrong");

        Assert.Null(sid);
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

        Assert.Equal("anonymous_no_auth_required", token);
        Assert.Equal("/api/v2/app/webapiVersion", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetTorrentsAsync_AttachesSidCookieOnlyWhenAuthenticated()
    {
        var handler = StubHttpMessageHandler.Json("[]");
        var client = new QbittorrentClient(new HttpClient(handler), NullLogger<QbittorrentClient>.Instance);

        await client.GetTorrentsAsync("http://localhost:8080", "my-sid");
        Assert.True(handler.LastRequest!.Headers.TryGetValues("Cookie", out var cookieValues));
        Assert.Equal("SID=my-sid", Assert.Single(cookieValues));

        await client.GetTorrentsAsync("http://localhost:8080", "anonymous_no_auth_required");
        Assert.False(handler.LastRequest!.Headers.Contains("Cookie"));
    }
}
