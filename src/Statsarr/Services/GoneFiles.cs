using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>Finds the files that Plex still lists after they left the disk.</summary>
public class GoneFiles(IDbContextFactory<AppDbContext> factory)
{
    /// <summary>
    /// Marks the files of Plex that are not on the disk. The last scan only says where to look: a newer file is missing from it too, so each one is looked up again.
    /// </summary>
    /// <returns>The libraries whose folders Statsarr can all see now. Only their trash is safe to empty.</returns>
    public Task<HashSet<string>> CheckAsync(CancellationToken ct = default) => Task.Run(() => CheckCoreAsync(null, true, ct), ct);

    /// <summary>
    /// Only compares with the last scan, so it wakes no sleeping disk. A file that is missing from the scan keeps what the last <see cref="CheckAsync"/> said.
    /// </summary>
    /// <param name="removed">Files that are known to have left the disk now.</param>
    public Task CompareAsync(IReadOnlyCollection<string>? removed = null, CancellationToken ct = default) => Task.Run(() => CheckCoreAsync(removed, false, ct), ct);

    // The files as they were when nothing was left to change.
    private volatile string? _compared;

    /// <summary>Like <see cref="CompareAsync"/>, but only after a scan, a sync or a deletion changed the files. A mark does not.</summary>
    public async Task CompareChangesAsync(CancellationToken ct = default)
    {
        var before = await StateAsync(ct);
        if (before == _compared) return;
        await CompareAsync(ct: ct);
        // It may have changed the files itself, or something else did meanwhile.
        _compared = await StateAsync(ct) == before ? before : null;
    }

    private Task<string> StateAsync(CancellationToken ct) => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var syncs = await db.AppConfigs.Where(c => c.Id == 1).Select(c => new { c.PlexLastSync, c.FileScannerLastSync }).FirstOrDefaultAsync(ct);
        var folders = await db.PlexLibraryRecords.OrderBy(l => l.Id).Select(l => l.LibraryKey + l.Folders).ToListAsync(ct);
        var files = await db.FileRecords.GroupBy(f => f.LastScanned == FileRecord.Gone).OrderBy(g => g.Key).Select(g => new { g.Key, Count = g.Count(), Last = g.Max(f => f.Id), Size = g.Sum(f => f.Size) }).ToListAsync(ct);
        var movies = await db.PlexMovieFileRecords.GroupBy(f => f.IsGone).OrderBy(g => g.Key).Select(g => new { g.Key, Count = g.Count(), Last = g.Max(f => f.Id), Size = g.Sum(f => f.Size) }).ToListAsync(ct);
        var episodes = await db.PlexEpisodeFileRecords.GroupBy(f => f.IsGone).OrderBy(g => g.Key).Select(g => new { g.Key, Count = g.Count(), Last = g.Max(f => f.Id), Size = g.Sum(f => f.Size) }).ToListAsync(ct);
        return string.Join('|', [$"{syncs?.PlexLastSync:O} {syncs?.FileScannerLastSync:O}", .. folders, .. files.Concat(movies).Concat(episodes)]);
    }, ct);

    private async Task<HashSet<string>> CheckCoreAsync(IReadOnlyCollection<string>? removed, bool lookOnDisk, CancellationToken ct)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var folders = (await db.PlexLibraryRecords.Where(l => l.Folders != null && l.Folders != "").ToListAsync(ct))
            .ToDictionary(l => l.LibraryKey, l => l.Folders!.Split('\n'));
        var files = await db.PlexMovieFileRecords.Select(f => new PlexFile(f.Id, true, f.FilePath, f.Size, f.Movie!.LibraryKey, f.IsGone)).ToListAsync(ct);
        files.AddRange(await db.PlexEpisodeFileRecords.Select(f => new PlexFile(f.Id, false, f.FilePath, f.Size, f.Episode!.LibraryKey, f.IsGone)).ToListAsync(ct));
        var scanned = await db.FileRecords.Where(f => f.LastScanned != FileRecord.Gone).Select(f => new { f.FilePath, f.Size }).ToListAsync(ct);

        Func<string, bool?> onDisk = OnDisk;
        if (!lookOnDisk)
        {
            var known = scanned.Select(f => f.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var left = (removed ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            onDisk = path => known.Contains(path) ? true : left.Contains(path) ? false : null;
        }

        // Without a scan nothing is known, so nothing is called gone.
        var (gone, seen) = Look(files, scanned.Select(f => (f.FilePath, f.Size)), folders, onDisk, ct);
        foreach (var change in files.Where(f => f.IsGone != (scanned.Count > 0 && gone.GetValueOrDefault(f, f.IsGone))).GroupBy(f => (f.IsMovie, f.IsGone)))
            foreach (var ids in change.Select(f => f.Id).Chunk(500))
            {
                var now = !change.Key.IsGone;
                if (change.Key.IsMovie) await db.PlexMovieFileRecords.Where(f => ids.Contains(f.Id)).ExecuteUpdateAsync(set => set.SetProperty(f => f.IsGone, now), ct);
                else await db.PlexEpisodeFileRecords.Where(f => ids.Contains(f.Id)).ExecuteUpdateAsync(set => set.SetProperty(f => f.IsGone, now), ct);
            }
        return seen;
    }

    internal sealed record PlexFile(int Id, bool IsMovie, string Path, long Size, string Library, bool IsGone);

    /// <param name="folders">The folders of each library, as Plex names them.</param>
    /// <param name="onDisk">Null when that can't be told now.</param>
    /// <returns>Whether each file is gone, for those where that is certain, and the libraries whose folders are all in view.</returns>
    internal static (Dictionary<PlexFile, bool> Gone, HashSet<string> Seen) Look(IReadOnlyCollection<PlexFile> files, IEnumerable<(string Path, long Size)> scanned,
        IReadOnlyDictionary<string, string[]> folders, Func<string, bool?> onDisk, CancellationToken ct = default)
    {
        var paths = scanned.ToList();
        var known = paths.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var appFolders = AppFolders.Learn(files.Select(f => AppPath.Plex(f.Path, f.Size)), paths);

        var gone = new Dictionary<PlexFile, bool>();
        var missing = new List<(PlexFile File, List<string> Paths, (string, string) Folder)>();
        var present = new Dictionary<(string Library, string Folder), List<string>>();
        var unplaced = new HashSet<string>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (FolderOf(file, folders) is not { } folder) { unplaced.Add(file.Library); continue; }
            if (!present.TryGetValue((file.Library, folder), out var there)) present[(file.Library, folder)] = there = [];
            var here = appFolders.Places(AppPath.Plex(file.Path)).ToList();
            if (here.Find(known.Contains) is { } found)
            {
                there.Add(found);
                gone[file] = false;
            }
            else if (here.Count > 0) missing.Add((file, here, (file.Library, folder)));
        }

        // A folder on a drive that is not connected looks empty. Then its files are not gone, only out of view.
        var inView = present.Where(p => p.Value.Take(5).Any(path => onDisk(path) == true)).Select(p => p.Key).ToHashSet();
        foreach (var (file, here, folder) in missing)
        {
            ct.ThrowIfCancellationRequested();
            var states = here.Select(onDisk).ToList();
            if (states.Contains(true)) gone[file] = false;
            else if (inView.Contains(folder) && states.All(s => s == false)) gone[file] = true;
        }
        return (gone, present.Keys.Select(k => k.Library).Distinct().Where(l => !unplaced.Contains(l) && present.Keys.Where(k => k.Library == l).All(inView.Contains)).ToHashSet());
    }

    private static string? FolderOf(PlexFile file, IReadOnlyDictionary<string, string[]> folders) => folders.GetValueOrDefault(file.Library, [])
        .Where(folder => Split(folder) is { Length: > 0 } parts && Split(file.Path).Take(parts.Length).SequenceEqual(parts, StringComparer.OrdinalIgnoreCase))
        .MaxBy(folder => folder.Length);

    /// <summary>Only a clear answer counts: a server that is asleep or a folder without access says nothing about the file.</summary>
    internal static bool? OnDisk(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private static string[] Split(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
}
