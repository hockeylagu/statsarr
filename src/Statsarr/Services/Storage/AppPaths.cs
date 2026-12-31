using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>A file as an app calls it.</summary>
/// <param name="Instance">Which one, for an app that can be there more than once.</param>
/// <param name="Size">Null when the app does not say.</param>
public readonly record struct AppPath(string App, int Instance, string Path, long? Size = null)
{
    public static AppPath Plex(string path, long? size = null) => new("Plex", 0, path, size);
    public static AppPath Radarr(int instance, string path) => new("Radarr", instance, path);
    public static AppPath Sonarr(int instance, string path) => new("Sonarr", instance, path);
    public static AppPath Torrent(TorrentRecord torrent, string name, long? size = null) => Torrent(torrent.QbittorrentInstanceId, torrent.SavePath, name, size);
    public static AppPath Torrent(int instance, string savePath, string name, long? size = null) => new("qBittorrent", instance, $"{savePath.TrimEnd('/', '\\')}/{name}", size);
}

/// <summary>
/// Each app has the same folders under another name (/data in Plex can be /data/media here), and two apps can have another folder under the same name.
/// The files that an app and the last scan both have say which folder is which. This is the only place where a path of an app becomes one on the disk.
/// </summary>
public sealed class AppFolders
{
    /// <param name="Start">The start of a path in the app, without slashes around it.</param>
    /// <param name="Disk">What that start is on the disk.</param>
    /// <param name="Share">How many of the files in the folder agree, from 0 to 1.</param>
    private sealed record Place(string Start, string Disk, char Slash, double Share);

    /// <summary>Fewer agree when only some files were moved, or happen to have the same name.</summary>
    private const double MinShare = 0.1;
    // What each folder of an app can be, the likeliest first. The deepest folder that a file is in counts.
    private readonly Dictionary<(string App, int Instance), (HashSet<string> Names, Dictionary<string, List<Place>> Places)> _folders = [];

    public static AppFolders Learn(IEnumerable<AppPath> files, IEnumerable<(string Path, long Size)> scanned)
    {
        var byName = new Dictionary<string, List<(string Path, long Size)>>(StringComparer.OrdinalIgnoreCase);
        var named = byName.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var file in scanned)
        {
            var name = NameOf(file.Path);
            if (!named.TryGetValue(name, out var same)) named[name] = same = [];
            same.Add(file);
        }

        var folders = new AppFolders();
        foreach (var app in files.GroupBy(f => (f.App, f.Instance)))
        {
            var known = new List<(string Path, List<(string Start, string Disk, char Slash)> Says)>();
            foreach (var file in app)
            {
                if (!named.TryGetValue(NameOf(file.Path), out var same)) continue;
                var most = 0;
                List<(string Path, long Size)> closest = [];
                foreach (var other in same)
                {
                    if (file.Size != null && file.Size != other.Size) continue;
                    var shared = SharedEnd(file.Path, other.Path);
                    if (shared < most) continue;
                    if (shared > most) closest.Clear();
                    most = shared;
                    closest.Add(other);
                }
                // The last folder has to be the same too, or any download with that name would do.
                if (most < 2) continue;
                var start = Clean(Without(file.Path, most));
                known.Add((Clean(file.Path), [.. closest.Select(o => (start, Without(o.Path, most).ToString(), o.Path.Contains('\\') ? '\\' : '/')).Distinct()]));
            }
            var starts = known.Select(f => f.Says[0].Start).ToHashSet(StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();
            var places = known.GroupBy(f => { FolderOf(f.Path, starts, out var folder); return folder!; }).ToDictionary(g => g.Key, g => g.SelectMany(f => f.Says)
                .GroupBy(s => s).Select(s => new Place(s.Key.Start, s.Key.Disk, s.Key.Slash, (double)s.Count() / g.Count())).Where(p => p.Share >= MinShare)
                .OrderByDescending(p => p.Share).ThenByDescending(p => p.Start.Length).ThenBy(p => p.Disk.Length).ThenBy(p => p.Disk, StringComparer.Ordinal).ToList());
            folders._folders[app.Key] = (places.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), places);
        }
        return folders;
    }

    /// <summary>Where a file or folder of an app can be on the disk, the likeliest first. Empty when that is not known.</summary>
    public IEnumerable<string> Places(AppPath file) => Ranked(file).Select(p => p.Path);

    /// <summary>Where it is on the disk, whether the scan has seen it or not. Otherwise what the app calls it.</summary>
    public string Name(AppPath file) => Places(file).FirstOrDefault() ?? file.Path;

    private IEnumerable<(string Path, double Share)> Ranked(AppPath file)
    {
        if (!_folders.TryGetValue((file.App, file.Instance), out var folders)) return [];
        var path = Clean(file.Path);
        if (!FolderOf(path, folders.Names.GetAlternateLookup<ReadOnlySpan<char>>(), out var folder)) return [];
        return folders.Places[folder!].Select(p => (string.Concat(p.Disk, p.Start.Length == path.Length ? "" : p.Slash == '/' ? "/" : "\\", p.Slash == '/' ? Rest(path, p.Start) : Rest(path, p.Start).ToString().Replace('/', p.Slash)), p.Share));
    }

    private static ReadOnlySpan<char> Rest(string path, string start) => path.AsSpan(start.Length).TrimStart('/');

    public static Dictionary<string, FileRecord> ByPath(IReadOnlyCollection<FileRecord> scanned)
    {
        var files = new Dictionary<string, FileRecord>(scanned.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var file in scanned) files.TryAdd(file.FilePath, file);
        return files;
    }

    /// <summary>The scanned file that an app means. Null when there is none, or when it can be more than one.</summary>
    public FileRecord? Find(AppPath file, IReadOnlyDictionary<string, FileRecord> scanned)
    {
        (FileRecord Record, double Share)? found = null;
        foreach (var (path, share) in Ranked(file))
        {
            if (found is { } first && share < first.Share) break;
            if (!scanned.TryGetValue(path, out var record) || file.Size != null && file.Size != record.Size) continue;
            if (found is { } other && (other.Record.Identity == null || other.Record.Identity != record.Identity)) return null;
            found ??= (record, share);
        }
        return found?.Record;
    }

    /// <summary>How many folders and names are the same, counted from the end.</summary>
    public static int SharedEnd(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        for (int n = 0; ; n++)
        {
            var part = LastPart(ref a);
            if (part.Length == 0 || !part.Equals(LastPart(ref b), StringComparison.OrdinalIgnoreCase)) return n;
        }
    }

    private static ReadOnlySpan<char> NameOf(ReadOnlySpan<char> path)
    {
        path = path.TrimEnd("/\\");
        return path[(path.LastIndexOfAny('/', '\\') + 1)..];
    }

    private static ReadOnlySpan<char> Without(ReadOnlySpan<char> path, int parts)
    {
        for (; parts > 0; parts--) LastPart(ref path);
        return path.TrimEnd("/\\");
    }

    // Takes the last part off a path. Empty when there is none left.
    private static ReadOnlySpan<char> LastPart(ref ReadOnlySpan<char> path)
    {
        path = path.TrimEnd("/\\");
        var cut = path.LastIndexOfAny('/', '\\') + 1;
        var part = path[cut..];
        path = path[..cut];
        return part;
    }

    private static string Clean(ReadOnlySpan<char> path)
    {
        path = path.Trim("/\\");
        var clean = path.ToString();
        if (path.Contains('\\')) clean = clean.Replace('\\', '/');
        while (clean.Contains("//", StringComparison.Ordinal)) clean = clean.Replace("//", "/");
        return clean;
    }

    /// <summary>The deepest of the known folders that a path is in, or is.</summary>
    private static bool FolderOf(ReadOnlySpan<char> path, HashSet<string>.AlternateLookup<ReadOnlySpan<char>> known, out string? folder)
    {
        while (!known.TryGetValue(path, out folder))
        {
            if (path.IsEmpty) return false;
            path = path[..Math.Max(path.LastIndexOf('/'), 0)];
        }
        return true;
    }
}

/// <summary>Keeps what <see cref="AppFolders"/> found out, until a scan or a sync changes the files.</summary>
public sealed class AppPaths(IDbContextFactory<AppDbContext> factory)
{
    private sealed record Known(string State, AppFolders Folders);
    private volatile Known? _known;

    public Task<AppFolders> GetAsync(CancellationToken ct = default) => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync(ct);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var state = await StateAsync(db, ct);
        if (_known is { } known && known.State == state) return known.Folders;

        var files = await db.PlexMovieFileRecords.Select(f => new { f.FilePath, f.Size }).Concat(db.PlexEpisodeFileRecords.Select(f => new { f.FilePath, f.Size })).Distinct()
            .Select(f => AppPath.Plex(f.FilePath, f.Size)).ToListAsync(ct);
        files.AddRange(await db.RadarrMovieRecords.Where(m => m.FilePath != null).Select(m => AppPath.Radarr(m.RadarrInstanceId, m.FilePath!)).ToListAsync(ct));
        files.AddRange(await db.SonarrEpisodeRecords.Where(e => e.FilePath != null).Select(e => AppPath.Sonarr(e.Series!.SonarrInstanceId, e.FilePath!)).ToListAsync(ct));
        files.AddRange(await db.TorrentFileRecords.Select(f => AppPath.Torrent(f.TorrentRecord.QbittorrentInstanceId, f.TorrentRecord.SavePath, f.Name, f.Size)).ToListAsync(ct));
        var scanned = await db.FileRecords.Where(f => f.LastScanned != FileRecord.Gone).Select(f => new { f.FilePath, f.Size }).ToListAsync(ct);
        var folders = AppFolders.Learn(files, scanned.Select(f => (f.FilePath, f.Size)));
        _known = new(state, folders);
        return folders;
    }, ct);

    private static async Task<string> StateAsync(AppDbContext db, CancellationToken ct)
    {
        var config = await db.AppConfigs.Where(c => c.Id == 1).Select(c => new { c.RootScanFolder, c.FileScannerLastSync, c.PlexLastSync }).FirstOrDefaultAsync(ct);
        DateTime?[] syncs = [config?.FileScannerLastSync, config?.PlexLastSync, .. await db.RadarrInstances.OrderBy(i => i.Id).Select(i => i.LastSync).ToListAsync(ct),
            .. await db.SonarrInstances.OrderBy(i => i.Id).Select(i => i.LastSync).ToListAsync(ct), .. await db.QbittorrentInstances.OrderBy(i => i.Id).Select(i => i.LastSync).ToListAsync(ct)];
        // A deletion or a change on the disk is stored without a sync.
        int?[] last = [await db.FileRecords.MaxAsync(f => (int?)f.Id, ct), await db.PlexMovieFileRecords.MaxAsync(f => (int?)f.Id, ct), await db.PlexEpisodeFileRecords.MaxAsync(f => (int?)f.Id, ct),
            await db.RadarrMovieRecords.MaxAsync(m => (int?)m.Id, ct), await db.SonarrEpisodeRecords.MaxAsync(e => (int?)e.Id, ct), await db.TorrentFileRecords.MaxAsync(f => (int?)f.Id, ct)];
        return $"{config?.RootScanFolder}|{string.Join(' ', syncs.Select(s => s?.Ticks))}|{string.Join(' ', last)}";
    }
}
