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

    public static bool IsActive(string state)
    {
        if (string.IsNullOrEmpty(state)) return false;
        return state is ForcedUpload or ForcedDownload || state == Downloading || state == Uploading ||
               state.StartsWith("stalled") || state.Contains("checking") || 
               state.Contains("queued") || state == MetadataDownload || 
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
    public bool IsFinished => QbittorrentState.IsFinished(State);
    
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
}

public class QbitFile
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    [JsonPropertyName("size")]
    public long Size { get; set; }
}
