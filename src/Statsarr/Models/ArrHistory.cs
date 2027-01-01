namespace Statsarr.Models;

/// <summary>The parts of a Radarr or Sonarr history record that say which download became which file.</summary>
public interface IArrHistory
{
    string EventType { get; }
    string SourcePath { get; }
    string ImportedPath { get; }
    string? DownloadId { get; }
    /// <summary>The movie or episode file created by an import. Only import events have one.</summary>
    int? FileId { get; }
    DateTime Date { get; }
    string? DeleteReason { get; }
    string? Quality { get; }
    int Revision { get; }
    bool IsPack { get; }
    string? Indexer { get; }
    string? ReleaseSource { get; }
}

public static class ArrHistory
{
    public const string Grabbed = "grabbed";
    public const string Imported = "downloadFolderImported";
    public const string MovieRenamed = "movieFileRenamed";
    public const string EpisodeRenamed = "episodeFileRenamed";
    /// <summary>The reason of a deletion that made place for a better or repaired file.</summary>
    public const string Upgrade = "Upgrade";

    public static (string SourcePath, string ImportedPath, int? FileId) Read(string eventType, string? sourceTitle, Dictionary<string, string>? data)
    {
        string Get(string key) => data?.GetValueOrDefault(key) ?? string.Empty;
        if (eventType is MovieRenamed or EpisodeRenamed) return (Get("sourcePath"), Get("path"), null);
        var dropped = Get("droppedPath");
        return (dropped.Length > 0 ? dropped : sourceTitle ?? string.Empty, Get("importedPath"),
            eventType == Imported && int.TryParse(Get("fileId"), out var id) ? id : null);
    }

    /// <summary>
    /// Finds the library file name of one movie or episode, and the import it came from. Adds every earlier name of that file to
    /// <paramref name="sourceToImported"/>. The file reported by the service wins over history, which can end on the deletion
    /// of a replaced file or miss files that were never imported.
    /// </summary>
    public static (string? FileName, string? DownloadId, T? Record) Resolve<T>(
        IEnumerable<T> history, int? fileId, string? filePath, Dictionary<string, string> sourceToImported) where T : class, IArrHistory
    {
        var events = history.OrderBy(h => h.Date).ToList();
        string? original = null, imported = null, downloadId = null;
        T? record = null;

        foreach (var h in events)
        {
            var source = Path.GetFileName(h.SourcePath);
            var target = Path.GetFileName(h.ImportedPath);
            if (h.EventType == Imported)
            {
                (original, imported) = (source, target);
                if (!string.IsNullOrWhiteSpace(h.DownloadId)) downloadId = h.DownloadId;
            }
            else if (!string.IsNullOrEmpty(target)) imported = target;
            record = h;
            Link(original, imported);
            Link(source, imported);
        }

        if (string.IsNullOrEmpty(filePath)) return (string.IsNullOrEmpty(imported) ? null : imported, downloadId, record);

        var current = Path.GetFileName(filePath);
        var import = fileId > 0 ? events.LastOrDefault(h => h.FileId == fileId) : null;
        if (import != null)
        {
            (record, downloadId) = (import, string.IsNullOrWhiteSpace(import.DownloadId) ? null : import.DownloadId);
            foreach (var h in events.Where(h => h == import || h.EventType != Imported && h.Date >= import.Date))
            {
                Link(Path.GetFileName(h.SourcePath), current);
                Link(Path.GetFileName(h.ImportedPath), current);
            }
        }
        else if (!current.Equals(imported, StringComparison.OrdinalIgnoreCase))
        {
            // The history describes another file, for example one that was replaced by hand. When the new file is named
            // like the old download, that name must no longer lead to the old file.
            (record, downloadId) = (null, null);
            if (sourceToImported.TryGetValue(current, out var old) && old.Equals(imported, StringComparison.OrdinalIgnoreCase))
                sourceToImported.Remove(current);
        }
        return (current, downloadId, record);

        void Link(string? from, string? to)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return;
            if (from.Equals(to, StringComparison.OrdinalIgnoreCase)) sourceToImported.Remove(from);
            else sourceToImported[from] = to;
        }
    }
}
