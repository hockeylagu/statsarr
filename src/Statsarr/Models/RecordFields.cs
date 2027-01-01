using System.Reflection;
using System.Text.RegularExpressions;
using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Models;

/// <summary>What a synced record says, for people: without the numbers that only link records and what Statsarr works out, and with sizes, times and states in words.</summary>
public static partial class RecordFields
{
    // These find the title on other sites.
    private static readonly HashSet<string> PublicIds = ["TmdbId", "TvdbId", "ImdbId"];

    public static List<(string Label, string Value)> Of(object record) =>
    [
        .. record.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && IsSimple(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) && !IsInternal(p.Name))
            .Select(p => (LabelOf(p.Name), ValueOf(record, p.Name, p.GetValue(record))))
    ];

    private static bool IsSimple(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(DateTime) || type == typeof(decimal);

    private static bool IsInternal(string name) => !PublicIds.Contains(name)
        && (name.EndsWith("Id") || name.EndsWith("Ids") || name.EndsWith("Key") || name is "TorrentHash" or "TitleSlug" or "EventType");

    // "RequestedByUsername" becomes "Requested by username".
    private static string LabelOf(string name) => name switch
    {
        "LastUpdated" => "Last synced",
        "AirDateUtc" => "Aired",
        _ when PublicIds.Contains(name) => $"{name[..^2].ToUpperInvariant()} ID",
        _ => name[..1] + Capital().Replace(name[1..], m => " " + m.Value.ToLowerInvariant())
    };

    private static string ValueOf(object record, string name, object? value) => (record, name, value) switch
    {
        (_, _, null or "") => "—",
        (SeerRequestRecord, "Title", "TV Request" or "Movie Request") => "—", // Seer gave no name.
        (SeerRequestRecord, "Status", int status) => SeerRequestRecord.StatusText(status),
        (_, "Size" or "Downloaded" or "Uploaded", long bytes) => FormattingHelper.FormatSize(bytes),
        (PlexMovieFileRecord or PlexEpisodeFileRecord, "Duration", long ms) => ms > 0 ? $"{Math.Max(1, Math.Round(ms / 60_000d)):N0} min" : "—",
        // qBittorrent counts seconds, and has 0 or less for what did not happen yet.
        (TorrentRecord, "AddedOn" or "CompletionOn", long seconds) => seconds > 0 ? FormattingHelper.FormatDate(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime) : "—",
        (_, _, DateTime date) => FormattingHelper.FormatDate(date),
        (_, _, bool flag) => flag ? "Yes" : "No",
        _ => value.ToString() ?? "—"
    };

    [GeneratedRegex("(?<=[a-z0-9])[A-Z]")]
    private static partial Regex Capital();
}
