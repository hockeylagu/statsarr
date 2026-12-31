using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Statsarr.Models;

public class PlexMedia
{
    public string FilePath { get; set; } = string.Empty;
    public long Size { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public long Duration { get; set; } // in milliseconds
    public int Bitrate { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public string Container { get; set; } = string.Empty;
}

public class PlexLibrary
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    /// <summary>Moves when Plex scans the library or its content changes.</summary>
    public string ChangedAt { get; set; } = string.Empty;
    public List<string> Folders { get; set; } = [];
}

public class PlexMovie
{
    public string PlexKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public int? TmdbId { get; set; }
    public string? ImdbId { get; set; }
    public DateTime AddedAt { get; set; }
    public List<PlexMedia> Media { get; set; } = new();
}

public class PlexShow
{
    public string PlexKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public int? TvdbId { get; set; }
    public int? TmdbId { get; set; }
    public string? ImdbId { get; set; }
    public DateTime AddedAt { get; set; }
}

public class PlexEpisode
{
    public string PlexKey { get; set; } = string.Empty;
    public string ShowPlexKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }
    public DateTime AddedAt { get; set; }
    public List<PlexMedia> Media { get; set; } = new();
}

public class PlexPinDto
{
    public long Id { get; set; }
    public string? Code { get; set; }
    public string? AuthToken { get; set; }
}

public class PlexResourceDto
{
    public string? ClientIdentifier { get; set; }
    public string? AccessToken { get; set; }
}

public class PlexRootResponse
{
    [JsonPropertyName("MediaContainer")]
    public PlexMediaContainerDto? MediaContainer { get; set; }
}

public class PlexMediaContainerDto
{
    public int? TotalSize { get; set; }
    public string? MachineIdentifier { get; set; }
    [JsonPropertyName("Directory")]
    public List<PlexDirectoryDto>? Directory { get; set; }
    [JsonPropertyName("Metadata")]
    public List<PlexMetadataDto>? Metadata { get; set; }
}

public class PlexDirectoryDto
{
    public string? Key { get; set; }
    public string? Title { get; set; }
    public string? Type { get; set; }
    public long? UpdatedAt { get; set; }
    public long? ScannedAt { get; set; }
    public long? ContentChangedAt { get; set; }
    [JsonPropertyName("Location")]
    public List<PlexLocationDto>? Location { get; set; }
}

public class PlexLocationDto
{
    public string? Path { get; set; }
}

public class PlexMetadataDto
{
    public long? UpdatedAt { get; set; }
    public string? RatingKey { get; set; }
    public string? GrandparentRatingKey { get; set; }
    public string? Title { get; set; }
    public int? Year { get; set; }
    public int? ParentIndex { get; set; }
    public int? Index { get; set; }
    public long AddedAt { get; set; }
    [JsonPropertyName("Guid")]
    public List<PlexGuidDto>? Guid { get; set; }
    [JsonPropertyName("Media")]
    public List<PlexMediaDto>? Media { get; set; }
}

public class PlexGuidDto
{
    public string? Id { get; set; }
}

public class PlexMediaDto
{
    public long? Duration { get; set; }
    public int? Bitrate { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public string? Container { get; set; }
    public string? VideoResolution { get; set; }
    [JsonPropertyName("Part")]
    public List<PlexPartDto>? Part { get; set; }
}

public class PlexPartDto
{
    public string? File { get; set; }
    public long? Size { get; set; }
}
