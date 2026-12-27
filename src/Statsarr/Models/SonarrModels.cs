using System.Text.Json.Serialization;
using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Models;

public class SonarrSeriesResource
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("year")]
    public int Year { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("titleSlug")]
    public string? TitleSlug { get; set; }

    [JsonPropertyName("tvdbId")]
    public int TvdbId { get; set; }

    [JsonPropertyName("tags")]
    public List<int>? Tags { get; set; }

    [JsonPropertyName("monitored")]
    public bool Monitored { get; set; }

    [JsonPropertyName("alternateTitles")]
    public List<ArrTitleResource>? AlternateTitles { get; set; }
}

public class SonarrEpisodeResource
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("seriesId")]
    public int SeriesId { get; set; }

    [JsonPropertyName("seasonNumber")]
    public int SeasonNumber { get; set; }

    [JsonPropertyName("episodeNumber")]
    public int EpisodeNumber { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("monitored")]
    public bool Monitored { get; set; }

    [JsonPropertyName("episodeFile")]
    public ArrFileResource? EpisodeFile { get; set; }
}

public class SonarrHistoryResource
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("episodeId")]
    public int EpisodeId { get; set; }

    [JsonPropertyName("seriesId")]
    public int SeriesId { get; set; }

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

public class SonarrHistoryResponse
{
    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("pageSize")]
    public int PageSize { get; set; }

    [JsonPropertyName("totalRecords")]
    public int TotalRecords { get; set; }

    [JsonPropertyName("records")]
    public List<SonarrHistoryResource> Records { get; set; } = new();
}

public class SonarrLookupResult
{
    public Dictionary<string, List<(SonarrSeriesRecord? Series, SonarrEpisodeRecord? Episode, SonarrHistoryRecord? History)>> EpisodeByImportedFile { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> SourceToImportedMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> DownloadIdToImportedFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SonarrSeriesRecord> AllSeries { get; set; } = new();
    public List<SonarrEpisodeRecord> AllEpisodes { get; set; } = new();
}
public class SonarrSystemStatus
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
}
