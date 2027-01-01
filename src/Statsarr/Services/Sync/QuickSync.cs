using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>
/// A sync that reads only what changed. While it runs, it notes whether anything it saved matters to the matches,
/// because they take longer to calculate than the rest of it.
/// </summary>
public sealed class QuickSync : IDisposable
{
    private static readonly AsyncLocal<QuickSync?> Active = new();
    private volatile bool _changed;

    /// <summary>The quick sync that this code runs in, if any.</summary>
    public static QuickSync? Current => Active.Value;

    /// <summary>It runs every few minutes while someone looks, so its steps would fill the log.</summary>
    public static LogLevel LogLevel => Current == null ? LogLevel.Information : LogLevel.Debug;

    public bool Changed => _changed;
    public void MarkChanged() => _changed = true;

    public static QuickSync Start() => Active.Value = new QuickSync();
    public void Dispose() => Active.Value = null;

    private static readonly HashSet<Type> Synced =
    [
        typeof(PlexLibraryRecord), typeof(PlexMovieRecord), typeof(PlexMovieFileRecord), typeof(PlexShowRecord), typeof(PlexEpisodeRecord), typeof(PlexEpisodeFileRecord),
        typeof(RadarrMovieRecord), typeof(RadarrHistoryRecord), typeof(SonarrSeriesRecord), typeof(SonarrEpisodeRecord), typeof(SonarrHistoryRecord),
        typeof(TorrentRecord), typeof(TorrentFileRecord), typeof(TautulliHistoryRecord), typeof(SeerRequestRecord)
    ];

    private const string Date = nameof(TorrentRecord.LastUpdated);

    /// <summary>Called before each save.</summary>
    internal void Look(ChangeTracker tracker)
    {
        tracker.DetectChanges();
        foreach (var entry in tracker.Entries().Where(e => Synced.Contains(e.Metadata.ClrType)))
        {
            if (entry.State is EntityState.Added or EntityState.Deleted) _changed = true;
            if (entry.State != EntityState.Modified) continue;
            var changed = entry.Properties.Where(p => p.IsModified && p.Metadata.Name != Date).ToList();
            // Nothing new but the date, so there is nothing to write.
            if (changed.Count == 0) entry.State = EntityState.Unchanged;
            else if (changed.Any(Matters)) _changed = true;
        }
    }

    // Seeding torrents share a little more, and switch between sharing and waiting, all the time.
    private static bool Matters(PropertyEntry property) => (property.EntityEntry.Entity, property.Metadata.Name) switch
    {
        (TorrentRecord, nameof(TorrentRecord.Ratio) or nameof(TorrentRecord.Uploaded) or nameof(TorrentRecord.Tracker)) => false,
        (TorrentRecord torrent, nameof(TorrentRecord.State)) =>
            new TorrentRecord { State = (string)property.OriginalValue!, CompletionOn = torrent.CompletionOn } is var before
            && (before.IsActive, before.IsFinished) != (torrent.IsActive, torrent.IsFinished),
        (SonarrSeriesRecord, nameof(SonarrSeriesRecord.EpisodesKey)) => false,
        _ => true
    };
}
