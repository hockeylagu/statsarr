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

    [JsonPropertyName("friendly_name")]
    public string FriendlyName { get; set; } = string.Empty;

    [JsonPropertyName("grandparent_title")]
    public string GrandparentTitle { get; set; } = string.Empty;

    [JsonPropertyName("group_ids")]
    public string GroupIds { get; set; } = string.Empty;

    [JsonPropertyName("live")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? Live { get; set; }

    [JsonPropertyName("media_index")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? MediaIndex { get; set; }

    [JsonPropertyName("parent_media_index")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? ParentMediaIndex { get; set; }

    [JsonPropertyName("reference_id")]
    [JsonConverter(typeof(NullableIntConverter))]
    public int? ReferenceId { get; set; }

    [JsonPropertyName("started")]
    [JsonConverter(typeof(NullableLongConverter))]
    public long? Started { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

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
