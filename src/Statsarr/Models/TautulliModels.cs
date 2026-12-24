using System.Globalization;
using System.Text.Json;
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

    [JsonPropertyName("draw")]
    public int Draw { get; set; }

    [JsonPropertyName("total_duration")]
    public string TotalDuration { get; set; } = string.Empty;

    [JsonPropertyName("filter_duration")]
    public string FilterDuration { get; set; } = string.Empty;

    [JsonPropertyName("data")]
    public List<TautulliHistoryEntry> Data { get; set; } = new();
}

public class TautulliHistoryEntry
{
    [JsonPropertyName("row_id")]
    [JsonConverter(typeof(NullableLongConverter))]
    public long? RowId { get; set; }

    [JsonPropertyName("rating_key")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? RatingKey { get; set; }

    [JsonPropertyName("user")]
    public string User { get; set; } = string.Empty;

    [JsonPropertyName("user_id")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? UserId { get; set; }

    [JsonPropertyName("date")]
    [JsonConverter(typeof(NullableLongConverter))]
    public long? Date { get; set; } // Unix timestamp

    [JsonPropertyName("duration")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? Duration { get; set; }

    [JsonPropertyName("percent_complete")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? PercentComplete { get; set; }

    [JsonPropertyName("media_type")]
    public string MediaType { get; set; } = string.Empty;

    [JsonPropertyName("library_name")]
    public string LibraryName { get; set; } = string.Empty;

    [JsonPropertyName("full_title")]
    public string FullTitle { get; set; } = string.Empty;

    [JsonPropertyName("friendly_name")]
    public string FriendlyName { get; set; } = string.Empty;

    [JsonPropertyName("grandparent_rating_key")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? GrandparentRatingKey { get; set; }

    [JsonPropertyName("grandparent_title")]
    public string GrandparentTitle { get; set; } = string.Empty;

    [JsonPropertyName("original_title")]
    public string OriginalTitle { get; set; } = string.Empty;

    [JsonPropertyName("group_count")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? GroupCount { get; set; }

    [JsonPropertyName("group_ids")]
    public string GroupIds { get; set; } = string.Empty;

    [JsonPropertyName("guid")]
    public string Guid { get; set; } = string.Empty;

    [JsonPropertyName("ip_address")]
    public string IpAddress { get; set; } = string.Empty;

    [JsonPropertyName("live")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? Live { get; set; }

    [JsonPropertyName("location")]
    public string Location { get; set; } = string.Empty;

    [JsonPropertyName("machine_id")]
    public string MachineId { get; set; } = string.Empty;

    [JsonPropertyName("media_index")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? MediaIndex { get; set; }

    [JsonPropertyName("originally_available_at")]
    public string OriginallyAvailableAt { get; set; } = string.Empty;

    [JsonPropertyName("parent_media_index")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? ParentMediaIndex { get; set; }

    [JsonPropertyName("parent_rating_key")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? ParentRatingKey { get; set; }

    [JsonPropertyName("parent_title")]
    public string ParentTitle { get; set; } = string.Empty;

    [JsonPropertyName("paused_counter")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? PausedCounter { get; set; }

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = string.Empty;

    [JsonPropertyName("play_duration")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? PlayDuration { get; set; }

    [JsonPropertyName("product")]
    public string Product { get; set; } = string.Empty;

    [JsonPropertyName("player")]
    public string Player { get; set; } = string.Empty;

    [JsonPropertyName("reference_id")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? ReferenceId { get; set; }

    [JsonPropertyName("relayed")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? Relayed { get; set; }

    [JsonPropertyName("secure")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? Secure { get; set; }

    [JsonPropertyName("session_key")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? SessionKey { get; set; }

    [JsonPropertyName("started")]
    [JsonConverter(typeof(NullableLongConverter))]
    public long? Started { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }

    [JsonPropertyName("stopped")]
    [JsonConverter(typeof(NullableLongConverter))]
    public long? Stopped { get; set; }

    [JsonPropertyName("thumb")]
    public string Thumb { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("transcode_decision")]
    public string TranscodeDecision { get; set; } = string.Empty;

    [JsonPropertyName("watched_status")]
    [JsonConverter(typeof(NullableFloatConverter))]
    public float? WatchedStatus { get; set; }

    [JsonPropertyName("year")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? Year { get; set; }
}

public class NullableIntConverter : JsonConverter<int?>
{
    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string stringValue = reader.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(stringValue))
            {
                return null;
            }

            if (int.TryParse(stringValue, out int value))
            {
                return value;
            }
        }
        else if (reader.TokenType == JsonTokenType.Number)
        {
            if (reader.TryGetInt32(out int value))
            {
                return value;
            }
        }
        else if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        return null; // Or throw if we want to be strict, but Tautulli is messy.
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteNumberValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

public class NullableLongConverter : JsonConverter<long?>
{
    public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string stringValue = reader.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(stringValue))
            {
                return null;
            }

            if (long.TryParse(stringValue, out long value))
            {
                return value;
            }
        }
        else if (reader.TokenType == JsonTokenType.Number)
        {
            if (reader.TryGetInt64(out long value))
            {
                return value;
            }
        }
        else if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        return null;
    }

    public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteNumberValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

public class NullableFloatConverter : JsonConverter<float?>
{
    public override float? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string stringValue = reader.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(stringValue))
            {
                return null;
            }

            if (float.TryParse(stringValue, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out float value))
            {
                return value;
            }
        }
        else if (reader.TokenType == JsonTokenType.Number)
        {
            if (reader.TryGetSingle(out float value))
            {
                return value;
            }
        }
        else if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        return null;
    }

    public override void Write(Utf8JsonWriter writer, float? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteNumberValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
