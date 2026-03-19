using System.Text.Json.Serialization;

namespace Statsarr.Models;

public class TautulliResponse<T>
{
    [JsonPropertyName("response")]
    public TautulliResponseData<T> Response { get; set; } = new();
}

public class TautulliResponseData<T>
{
    [JsonPropertyName("result")]
    public string Result { get; set; } = string.Empty;

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("data")]
    public T? Data { get; set; }
}

public class TautulliHistoryData
{
    [JsonPropertyName("recordsFiltered")]
    public int RecordsFiltered { get; set; }

    [JsonPropertyName("recordsTotal")]
    public int RecordsTotal { get; set; }

    [JsonPropertyName("data")]
    public List<TautulliHistoryEntry> Data { get; set; } = new();
}

public class TautulliHistoryEntry
{
    [JsonPropertyName("row_id")]
    public long RowId { get; set; }

    [JsonPropertyName("rating_key")]
    public int? RatingKey { get; set; }

    [JsonPropertyName("user")]
    public string User { get; set; } = string.Empty;

    [JsonPropertyName("user_id")]
    public int UserId { get; set; }

    [JsonPropertyName("date")]
    public long Date { get; set; } // Unix timestamp

    [JsonPropertyName("duration")]
    public int Duration { get; set; }

    [JsonPropertyName("percent_complete")]
    public int PercentComplete { get; set; }

    [JsonPropertyName("media_type")]
    public string MediaType { get; set; } = string.Empty;

    [JsonPropertyName("library_name")]
    public string LibraryName { get; set; } = string.Empty;

    [JsonPropertyName("full_title")]
    public string FullTitle { get; set; } = string.Empty;
}
