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

    /// <summary>"all" or "none": what happens with seasons announced later. Older versions of Sonarr don't have it.</summary>
    [JsonPropertyName("monitorNewItems")]
    public string? MonitorNewItems { get; set; }

    [JsonPropertyName("seasons")]
    public List<SonarrSeasonResource>? Seasons { get; set; }

    [JsonPropertyName("alternateTitles")]
    public List<ArrTitleResource>? AlternateTitles { get; set; }

    /// <summary>Sonarr would download episodes that come out later: of a new season, or of one that is not complete yet.</summary>
    public bool MonitorsNext => Monitored && (MonitorNewItems != "none" ||
        EmptySeasons.Any() || AiringSeasons.Any());

    /// <summary>Monitored seasons without files. Seer shows them as requested already, also when the show itself is not monitored.</summary>
    public IEnumerable<int> EmptySeasons => MonitoredSeasons.Where(s => s.Statistics is not { EpisodeFileCount: > 0 }).Select(s => s.SeasonNumber);

    /// <summary>Monitored seasons with files that get more episodes. Seer takes no request for the rest of them.</summary>
    public IEnumerable<int> AiringSeasons => MonitoredSeasons.Where(s => s.Statistics is { EpisodeFileCount: > 0 } files
        && (files.NextAiring != null || s.SeasonNumber == LastSeasonWithFiles && (Status is "continuing" or "upcoming") && files.TotalEpisodeCount > files.EpisodeCount)).Select(s => s.SeasonNumber);

    // On a break, a season has episodes to come without a date. Earlier seasons only have ones that were skipped.
    private int LastSeasonWithFiles => (Seasons ?? []).Where(s => s.Statistics is { EpisodeFileCount: > 0 }).Max(s => (int?)s.SeasonNumber) ?? 0;

    /// <summary>Changes when episodes were added, downloaded, upgraded, deleted or unmonitored, so they have to be read again.</summary>
    public string EpisodesKey => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
        string.Join(";", (Seasons ?? []).Select(s => FormattableString.Invariant(
            $"{s.SeasonNumber},{s.Monitored},{s.Statistics?.EpisodeFileCount},{s.Statistics?.EpisodeCount},{s.Statistics?.TotalEpisodeCount},{s.Statistics?.SizeOnDisk},{s.Statistics?.NextAiring:O}"))))))[..16];

    private IEnumerable<SonarrSeasonResource> MonitoredSeasons => (Seasons ?? []).Where(s => s is { SeasonNumber: > 0, Monitored: true });
}

public class SonarrSeasonResource
{
    [JsonPropertyName("seasonNumber")]
    public int SeasonNumber { get; set; }

    [JsonPropertyName("monitored")]
    public bool Monitored { get; set; }

    [JsonPropertyName("statistics")]
    public SonarrSeasonStatistics? Statistics { get; set; }
}

public class SonarrSeasonStatistics
{
    [JsonPropertyName("episodeFileCount")]
    public int EpisodeFileCount { get; set; }

    /// <summary>Episodes with a file, and monitored ones that are out.</summary>
    [JsonPropertyName("episodeCount")]
    public int EpisodeCount { get; set; }

    /// <summary>Every episode, also those that are not out yet.</summary>
    [JsonPropertyName("totalEpisodeCount")]
    public int TotalEpisodeCount { get; set; }

    [JsonPropertyName("sizeOnDisk")]
    public long SizeOnDisk { get; set; }

    [JsonPropertyName("nextAiring")]
    public DateTime? NextAiring { get; set; }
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

    /// <summary>Null while the date is not known.</summary>
    [JsonPropertyName("airDateUtc")]
    public DateTime? AirDateUtc { get; set; }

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
    [JsonPropertyName("appName")]
    public string? AppName { get; set; }
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
}
