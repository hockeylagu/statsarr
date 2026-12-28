using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Statsarr.Helpers;

/// <summary>Says which settings an edit changes, for the log. Addresses, names of users, keys and passwords are only named.</summary>
public static partial class ChangedSettings
{
    private static readonly HashSet<string> WithValue = ["Name", "RootScanFolder", "SyncSchedule", "ScanSchedule", "RemotePath", "LocalPath"];

    // What Statsarr keeps there itself.
    private static bool IsSetting(string name) => !name.Contains("Last") && !name.StartsWith("Matches", StringComparison.Ordinal)
        && name is not ("HistoryImported" or "PlexMachineId" or "PlexClientIdentifier");

    public static string Of(EntityEntry entry) => string.Join(", ", entry.Properties
        .Where(p => p.IsModified && IsSetting(p.Metadata.Name) && Text(p.OriginalValue) != Text(p.CurrentValue))
        .Select(p => Label(p.Metadata.Name) + (WithValue.Contains(p.Metadata.Name) ? $" {Shown(p.OriginalValue)} → {Shown(p.CurrentValue)}" : "")));

    private static string Text(object? value) => value?.ToString() ?? "";
    private static string Shown(object? value) => Text(value) is { Length: > 0 } text ? text : "none";
    private static string Label(string name) => Words().Replace(name, " ").ToLowerInvariant().Replace("url", "URL").Replace("api", "API");

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex Words();
}
