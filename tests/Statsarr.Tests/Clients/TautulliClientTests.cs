using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Clients;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Clients;

public class TautulliClientTests
{
    [Fact]
    public async Task GetHistoryAsync_ThrowsOnHttp200ApiLevelError()
    {
        const string errorJson = """
        {
            "response": {
                "result": "error",
                "message": "Invalid apikey"
            }
        }
        """;

        var handler = StubHttpMessageHandler.Json(errorJson);
        var client = new TautulliClient(new HttpClient(handler), NullLogger<TautulliClient>.Instance);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetHistoryAsync("http://localhost:8181", "bad-key"));

        Assert.Contains("Invalid apikey", ex.Message);
    }

    [Fact]
    public async Task GetHistoryAsync_ReturnsDataAndAppendsExtraParametersOnSuccess()
    {
        const string successJson = """
        {
            "response": {
                "result": "success",
                "data": {
                    "data": [
                        { "row_id": 42, "rating_key": 7, "user": "alice", "date": 1700000000 }
                    ]
                }
            }
        }
        """;

        var handler = StubHttpMessageHandler.Json(successJson);
        var client = new TautulliClient(new HttpClient(handler), NullLogger<TautulliClient>.Instance);

        var data = await client.GetHistoryAsync(
            "localhost:8181",
            "good-key",
            start: 100,
            length: 50,
            extraParameters: new Dictionary<string, string> { ["after"] = "2026-06-01" });

        Assert.NotNull(data);
        var entry = Assert.Single(data!.Data);
        Assert.Equal(42L, entry.RowId);
        Assert.Equal("alice", entry.User);

        var query = handler.LastRequest!.RequestUri!.Query;
        Assert.Contains("start=100", query);
        Assert.Contains("length=50", query);
        Assert.Contains("after=2026-06-01", query);
    }

    [Fact]
    public async Task GetHistoryAsync_GivesTheReasonOfARefusal()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"response":{"result":"error","message":"Invalid apikey","data":{}}}""", System.Text.Encoding.UTF8, "application/json")
        }));
        var client = new TautulliClient(new HttpClient(handler), NullLogger<TautulliClient>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetHistoryAsync("http://localhost:8181", "bad-key"));

        Assert.Contains("Invalid apikey", error.Message);
    }
}
