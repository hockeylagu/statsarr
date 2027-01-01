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

    /// <summary>"tba", "announced", "inCinemas", "released" or "deleted".</summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("digitalRelease")]
    public DateTime? DigitalRelease { get; set; }

    [JsonPropertyName("physicalRelease")]
    public DateTime? PhysicalRelease { get; set; }

    [JsonPropertyName("added")]
    public DateTime? Added { get; set; }

    [JsonPropertyName("movieFile")]
    public ArrFileResource? MovieFile { get; set; }

    [JsonPropertyName("originalTitle")]
    public string? OriginalTitle { get; set; }

    [JsonPropertyName("alternateTitles")]
    public List<ArrTitleResource>? AlternateTitles { get; set; }
}

public class ArrTitleResource
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>One name per line, or null when there are none.</summary>
    public static string? Join(IEnumerable<ArrTitleResource>? titles, params string?[] more)
    {
        var names = (titles ?? []).Select(t => t.Title).Concat(more).Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!.ReplaceLineEndings(" ").Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count == 0 ? null : string.Join('\n', names);
    }
}

/// <summary>The quality of a file in the history, and whether its release was repaired.</summary>
public class ArrQualityResource
{
    [JsonPropertyName("quality")]
    public ArrQualityName? Quality { get; set; }

    [JsonPropertyName("revision")]
    public ArrQualityRevision? Revision { get; set; }
}

public class ArrQualityName
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

public class ArrQualityRevision
{
    [JsonPropertyName("version")]
    public int Version { get; set; }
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

    [JsonPropertyName("quality")]
    public ArrQualityResource? Quality { get; set; }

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
    [JsonPropertyName("appName")]
    public string? AppName { get; set; }
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
}
