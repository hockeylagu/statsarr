using System.Text.Json;
using System.Text.Json.Serialization;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Clients;

public class TautulliModelTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    [Fact]
    public void TautulliModels_DeserializesEmptyStringsInNumericFields_WithoutThrowing()
    {
        const string json = """
        {
            "row_id": "100",
            "rating_key": "",
            "play_duration": "",
            "started": "",
            "stopped": "",
            "watched_status": "",
            "user": "alice"
        }
        """;

        var entry = JsonSerializer.Deserialize<TautulliHistoryEntry>(json, JsonOptions);

        Assert.NotNull(entry);
        Assert.Equal(100L, entry!.RowId);
        Assert.Null(entry.RatingKey);
        Assert.Null(entry.PlayDuration);
        Assert.Null(entry.Started);
        Assert.Null(entry.Stopped);
        Assert.Null(entry.WatchedStatus);
        Assert.Equal("alice", entry.User);
    }

    [Fact]
    public void TautulliModels_DeserializesNumericAndStringValuesInNumericFields()
    {
        const string json = """
        {
            "play_duration": "3600",
            "started": 1700000000,
            "stopped": "1700003600",
            "watched_status": "0.5"
        }
        """;

        var entry = JsonSerializer.Deserialize<TautulliHistoryEntry>(json, JsonOptions);

        Assert.NotNull(entry);
        Assert.Equal(3600, entry!.PlayDuration);
        Assert.Equal(1700000000L, entry.Started);
        Assert.Equal(1700003600L, entry.Stopped);
        Assert.Equal(0.5f, entry.WatchedStatus);
    }
}
