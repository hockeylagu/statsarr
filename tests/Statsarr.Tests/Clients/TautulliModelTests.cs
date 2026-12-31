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
            "duration": "",
            "date": "",
            "user": "alice"
        }
        """;

        var entry = JsonSerializer.Deserialize<TautulliHistoryEntry>(json, JsonOptions);

        Assert.NotNull(entry);
        Assert.Equal(100L, entry!.RowId);
        Assert.Null(entry.RatingKey);
        Assert.Null(entry.Duration);
        Assert.Null(entry.Date);
        Assert.Equal("alice", entry.User);
    }

    [Fact]
    public void TautulliModels_DeserializesNumericAndStringValuesInNumericFields()
    {
        const string json = """
        {
            "row_id": 100,
            "duration": "3600",
            "percent_complete": 95,
            "date": "1700003600"
        }
        """;

        var entry = JsonSerializer.Deserialize<TautulliHistoryEntry>(json, JsonOptions);

        Assert.NotNull(entry);
        Assert.Equal(100L, entry!.RowId);
        Assert.Equal(3600, entry.Duration);
        Assert.Equal(95, entry.PercentComplete);
        Assert.Equal(1700003600L, entry.Date);
    }
}
