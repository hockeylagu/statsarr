using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Statsarr.Models;

public static class QbittorrentState
{
    public const string Error = "error";
    public const string MissingFiles = "missingFiles";
    public const string Uploading = "uploading";
    public const string PausedUpload = "pausedUP";
    public const string QueuedUpload = "queuedUP";
    public const string StalledUpload = "stalledUP";
    public const string CheckingUpload = "checkingUP";
    public const string ForcedUpload = "forcedUP";
    public const string Allocating = "allocating";
    public const string Downloading = "downloading";
    public const string MetadataDownload = "metaDL";
    public const string ForcedMetadataDownload = "forcedMetaDL";
    public const string PausedDownload = "pausedDL";
    public const string QueuedDownload = "queuedDL";
    public const string StalledDownload = "stalledDL";
    public const string CheckingDownload = "checkingDL";
    public const string ForcedDownload = "forcedDL";
    public const string CheckingResumeData = "checkingResumeData";
    public const string Moving = "moving";
    public const string Unknown = "unknown";
    public const string StoppedDownload = "stoppedDL";
    public const string StoppedUpload = "stoppedUP";

    private static readonly HashSet<string> _finishedStates = new(StringComparer.OrdinalIgnoreCase)
    {
        Uploading, PausedUpload, QueuedUpload, StalledUpload, 
        CheckingUpload, ForcedUpload, StoppedUpload
    };

    public static bool IsFinished(string state)
    {
        if (string.IsNullOrEmpty(state)) return false;
        // The API maps generic completed items to having "UP" (uploading, pausedUP, etc)
        // explicitly checking hashset handles "uploading" and avoids allocating substrings for Contains
        return _finishedStates.Contains(state) || state.Contains("UP", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A completed torrent can also be moving, checked at startup or in error, and its state then does not say it is complete.</summary>
    public static bool IsFinished(string state, long completionOn) =>
        IsFinished(state) || (state is Moving or CheckingResumeData or Error) && completionOn is > 0 and < uint.MaxValue;

    /// <summary>The names qBittorrent itself shows for its states. Whether a seed is idle changes too fast to show.</summary>
    public static string Label(string state) => state switch
    {
        Error => "Errored",
        MissingFiles => "Missing files",
        Uploading or StalledUpload => "Seeding",
        ForcedUpload => "Seeding (forced)",
        QueuedUpload or QueuedDownload => "Queued",
        PausedUpload or StoppedUpload => "Completed",
        PausedDownload or StoppedDownload => "Stopped",
        CheckingUpload or CheckingDownload or CheckingResumeData => "Checking",
        Downloading => "Downloading",
        StalledDownload => "Stalled",
        ForcedDownload => "Downloading (forced)",
        MetadataDownload or ForcedMetadataDownload => "Getting metadata",
        Allocating => "Allocating",
        Moving => "Moving",
        _ => string.IsNullOrEmpty(state) ? "Unknown" : state
    };

    public static bool IsActive(string state)
    {
        if (string.IsNullOrEmpty(state)) return false;
        return state is ForcedUpload or ForcedDownload || state == Downloading || state == Uploading ||
               state.StartsWith("stalled") || state.Contains("checking") || 
               state.Contains("queued") || state is MetadataDownload or ForcedMetadataDownload ||
               state == Allocating || state == Moving;
    }
}

public class QbitTorrentItem
{
    [JsonPropertyName("hash")]
    public string Hash { get; set; } = string.Empty;
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    [JsonPropertyName("save_path")]
    public string SavePath { get; set; } = string.Empty;
    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;
    
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFinished => QbittorrentState.IsFinished(State, CompletionOn);
    
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsActive => QbittorrentState.IsActive(State);

    [JsonPropertyName("size")]
    public long Size { get; set; }
    [JsonPropertyName("ratio")]
    public double Ratio { get; set; }
    [JsonPropertyName("downloaded")]
    public long Downloaded { get; set; }
    [JsonPropertyName("uploaded")]
    public long Uploaded { get; set; }
    [JsonPropertyName("added_on")]
    public long AddedOn { get; set; }
    [JsonPropertyName("completion_on")]
    public long CompletionOn { get; set; }
    [JsonPropertyName("category")]
    public string Category { get; set; } = string.Empty;
    [JsonPropertyName("tags")]
    public string Tags { get; set; } = string.Empty;
    [JsonPropertyName("content_path")]
    public string ContentPath { get; set; } = string.Empty;
    /// <summary>The first tracker that works, or empty. Its address can hold a passkey, so only <see cref="TrackerHost"/> is stored.</summary>
    [JsonPropertyName("tracker")]
    public string? Tracker { get; set; }
    /// <summary>Names every tracker, also when none works.</summary>
    [JsonPropertyName("magnet_uri")]
    public string? MagnetUri { get; set; }

    /// <summary>The site of its tracker, such as "example.org". Null when it has none.</summary>
    [JsonIgnore]
    public string? TrackerHost => HostOf(Tracker) ?? (MagnetUri ?? "").Split('?', '&').Where(p => p.StartsWith("tr=", StringComparison.OrdinalIgnoreCase))
        .Select(p => HostOf(Uri.UnescapeDataString(p[3..]))).FirstOrDefault(h => h != null);

    /// <summary>The start of an ending with two parts, such as "co.uk".</summary>
    private static readonly HashSet<string> Endings = new(["co", "com", "net", "org", "eu"], StringComparer.OrdinalIgnoreCase);

    private static string? HostOf(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return null;
        var parts = uri.Host.Split('.');
        if (uri.HostNameType != UriHostNameType.Dns || parts.Length < 3) return uri.Host;
        // What comes before the site, such as "tracker", says nothing. It can also be a passkey.
        return string.Join('.', parts[^(Endings.Contains(parts[^2]) ? 3 : 2)..]);
    }

    /// <summary>Null when this qBittorrent version does not include the files in the torrent list.</summary>
    [JsonPropertyName("files")]
    public List<QbitFile>? Files { get; set; }
}

public class QbitFile
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    [JsonPropertyName("size")]
    public long Size { get; set; }
    /// <summary>0 means "do not download".</summary>
    [JsonPropertyName("priority")]
    public int Priority { get; set; } = 1;
}
