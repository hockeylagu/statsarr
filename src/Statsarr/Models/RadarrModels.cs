using System.Text.Json.Serialization;
using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Models;

public class RadarrMovieResource
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("year")]
    public int Year { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("tmdbId")]
    public int TmdbId { get; set; }

    [JsonPropertyName("tags")]
    public List<int>? Tags { get; set; }

    [JsonPropertyName("monitored")]
    public bool Monitored { get; set; }

    [JsonPropertyName("movieFile")]
    public ArrFileResource? MovieFile { get; set; }
}

public class ArrFileResource
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("path")]
    public string? Path { get; set; }
}

public class RadarrHistoryResource
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("movieId")]
    public int MovieId { get; set; }

    [JsonPropertyName("sourceTitle")]
    public string SourceTitle { get; set; } = string.Empty;

    [JsonPropertyName("eventType")]
    public string EventType { get; set; } = string.Empty;

    [JsonPropertyName("downloadId")]
    public string? DownloadId { get; set; }

    [JsonPropertyName("data")]
    [JsonConverter(typeof(SafeStringDictionaryConverter))]
    public Dictionary<string, string> Data { get; set; } = new();

    [JsonPropertyName("date")]
    public DateTime Date { get; set; }
}

public class RadarrHistoryResponse
{
    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("pageSize")]
    public int PageSize { get; set; }

    [JsonPropertyName("totalRecords")]
    public int TotalRecords { get; set; }

    [JsonPropertyName("records")]
    public List<RadarrHistoryResource> Records { get; set; } = new();
}

public class RadarrLookupResult
{
    public Dictionary<string, (RadarrMovieRecord? Movie, RadarrHistoryRecord? History)> MovieByImportedFile { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> SourceToImportedMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> DownloadIdToImportedFile { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RadarrMovieRecord> AllMovies { get; set; } = new();
}
public class RadarrSystemStatus
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
}
