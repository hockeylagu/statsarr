using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <param name="Paths">Every path that goes, also the hardlinks between them.</param>
/// <param name="Kept">Someone chose to keep it.</param>
/// <param name="RecycledAt">When the last of it was put in a recycle bin, when that is known.</param>
public record UnknownFile(string Name, List<string> Paths, long Size, RetentionPolicyRecord? Kept = null, DateTime? RecycledAt = null)
{
    /// <summary>What to keep: each file by its name, so it stays kept in another folder.</summary>
    public List<TitleSummary> KeepRows => [.. Paths.Select(p => Path.GetFileName(p)).DistinctBy(KeyOf).Select(name => new TitleSummary { FileName = name, StableKey = KeyOf(name) })];

    public static string KeyOf(string name) => $"disk:{name.ToLowerInvariant()}";
}

/// <summary>
/// Videos that Plex, Radarr, Sonarr and qBittorrent don't know, and what is in recycle bins. Deletes them when someone asks for it.
/// When in doubt a file counts as known: a wrong name in this list could cost someone a file.
/// </summary>
public class UnknownFiles(IDbContextFactory<AppDbContext> factory, IQbittorrentClient qbittorrent, IFileScannerService scanner, ILogger<UnknownFiles> logger)
{
    private const long MinSize = 50L * 1024 * 1024;
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(1), Settled = TimeSpan.FromDays(1);
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>From the last scan and sync, largest first, and then what someone keeps. Reads nothing from the disk.</summary>
    public Task<List<UnknownFile>> LoadAsync() => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync();
        var (files, kept) = (await FindAsync(db, []), await KeptAsync(db));
        // The names of one file stay together.
        var choices = files.Where(f => kept.ContainsKey(Path.GetFileName(f.FilePath))).DistinctBy(f => f.Identity).ToDictionary(f => f.Identity!, f => kept[Path.GetFileName(f.FilePath)]);
        return (List<UnknownFile>)[.. Group([.. files.Where(f => !choices.ContainsKey(f.Identity!))]),
            .. Group([.. files.Where(f => choices.ContainsKey(f.Identity!))]).Select(f => f with { Kept = f.Paths.Select(p => kept.GetValueOrDefault(Path.GetFileName(p))).First(k => k != null) })];
    });

    // By the name of the file.
    private static async Task<Dictionary<string, RetentionPolicyRecord>> KeptAsync(AppDbContext db)
    {
        var key = RetentionPolicyService.ItemKey(new TitleSummary { StableKey = UnknownFile.KeyOf("") });
        var today = DateOnly.FromDateTime(DateTime.Now);
        return (await db.RetentionPolicies.AsNoTracking().Where(p => p.StableKey.StartsWith(key)).ToListAsync())
            .Where(p => p.KeepUntilDate == null || p.KeepUntilDate >= today).ToDictionary(p => p.StableKey[key.Length..], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What waits in recycle bins, largest first. They empty themselves, so this is only for who can't wait.</summary>
    public Task<List<UnknownFile>> LoadRecycledAsync() => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync();
        return Group(await FindRecycledAsync(db));
    });

    /// <summary>Deletes these paths, which have to be in a recycle bin.</summary>
    public Task DeleteRecycledAsync(IReadOnlyCollection<string> paths, Action<FileStep>? onStep = null) => Task.Run(async () =>
    {
        await Lock.WaitAsync();
        try
        {
            using var db = await factory.CreateDbContextAsync();
            var recycled = (await FindRecycledAsync(db)).ToDictionary(f => f.FilePath);
            foreach (var path in paths)
                if (!recycled.TryGetValue(path, out var file) || GoneFiles.OnDisk(path) != false && !IsSame(file))
                    throw new DeletionStoppedException($"Nothing was deleted: {Path.GetFileName(path)} changed since the last scan.");
            await DeleteFilesAsync(db, paths, "from a recycle bin", onStep);
        }
        finally { Lock.Release(); }
    });

    /// <summary>Deletes these paths. Nothing is deleted when one of them is known by now, or changed.</summary>
    /// <exception cref="DeletionStoppedException">It was not safe, with the reason.</exception>
    public Task DeleteAsync(IReadOnlyCollection<string> paths, Action<FileStep>? onStep = null) => Task.Run(async () =>
    {
        await Lock.WaitAsync();
        try
        {
            using var db = await factory.CreateDbContextAsync();
            await RequireFreshAsync(db);
            var kept = await KeptAsync(db);
            if (paths.FirstOrDefault(p => kept.ContainsKey(Path.GetFileName(p))) is { } keep) throw new DeletionStoppedException($"Nothing was deleted: {Path.GetFileName(keep)} is kept now.");
            var live = new List<string>();
            foreach (var app in await db.QbittorrentInstances.AsNoTracking().ToListAsync())
            {
                onStep?.Invoke(new($"Checking {(app.Name.Contains("qBittorrent", StringComparison.OrdinalIgnoreCase) ? app.Name : $"qBittorrent ({app.Name})")}", 0, paths.Count));
                try
                {
                    var cookie = await qbittorrent.LoginAsync(app.Url, app.Username, app.Password);
                    foreach (var torrent in await qbittorrent.GetTorrentsAsync(app.Url, cookie))
                        live.AddRange([torrent.Name, torrent.ContentPath, .. torrent.Files?.Select(f => f.Name) ?? []]);
                }
                catch (Exception ex)
                {
                    throw new DeletionStoppedException($"Nothing was deleted. {SyncFailure.Describe(ex, "qBittorrent", app.Url)}");
                }
            }

            var unknown = (await FindAsync(db, live)).ToDictionary(f => f.FilePath);
            foreach (var path in paths)
            {
                if (!unknown.TryGetValue(path, out var file)) throw new DeletionStoppedException($"Nothing was deleted: an app uses {Path.GetFileName(path)} now.");
                if (GoneFiles.OnDisk(path) == false) continue;
                if (!IsSame(file) || IsRecent(path))
                    throw new DeletionStoppedException($"Nothing was deleted: {Path.GetFileName(path)} changed in the last day or since the last scan.");
            }

            await DeleteFilesAsync(db, paths, "which no app knows", onStep);
        }
        finally { Lock.Release(); }
    });

    private async Task DeleteFilesAsync(AppDbContext db, IReadOnlyCollection<string> paths, string why, Action<FileStep>? onStep)
    {
        try
        {
            foreach (var (index, path) in paths.Index())
            {
                onStep?.Invoke(new($"Deleting {Path.GetFileName(path)}{FileStep.Of(index + 1, paths.Count)}", index, paths.Count));
                // It can be gone already, with its folder.
                if (GoneFiles.OnDisk(path) == false) continue;
                File.Delete(path);
                logger.LogInformation("Deleted {Path}, {Why}", path, why);
            }
        }
        finally
        {
            onStep?.Invoke(new("Updating the list", paths.Count, paths.Count));
            var root = Path.GetFullPath(await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.RootScanFolder).FirstAsync());
            foreach (var folder in paths.Select(p => Path.GetDirectoryName(p)!).Distinct().Where(f => Parts(Path.GetRelativePath(root, f)).Length > 2 && !IsRecycleBin(Path.GetFileName(f)))) RemoveIfEmpty(folder);
            await scanner.UpdateFilesAsync(paths);
        }
    }

    private static bool IsSame(FileRecord file) => AllocationVerifier.Inspect(file.FilePath) is { } now && now.Identity == file.Identity && now.Size == file.Size;

    private static bool IsRecent(string path) => DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < Settled || DateTime.UtcNow - File.GetCreationTimeUtc(path) < Settled;

    private static void RemoveIfEmpty(string folder)
    {
        // Fails on a folder with anything in it, which is what should happen.
        try { Directory.Delete(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // What an app added after its last sync would look unknown.
    private static async Task RequireFreshAsync(AppDbContext db)
    {
        var config = await db.AppConfigs.AsNoTracking().FirstAsync(c => c.Id == 1);
        var syncs = new List<(string App, DateTime? At, string? Error)> { ("Plex", config.PlexLastSync, null) };
        syncs.AddRange((await db.RadarrInstances.AsNoTracking().ToListAsync()).Select(i => (i.Name, i.LastSync, i.LastSyncError)));
        syncs.AddRange((await db.SonarrInstances.AsNoTracking().ToListAsync()).Select(i => (i.Name, i.LastSync, i.LastSyncError)));
        syncs.AddRange((await db.QbittorrentInstances.AsNoTracking().ToListAsync()).Select(i => (i.Name, i.LastSync, i.LastSyncError)));
        var old = syncs.Where(s => s.At is not { } at || DateTime.UtcNow - at > Fresh || !string.IsNullOrEmpty(s.Error)).Select(s => s.App).ToList();
        if (old.Count > 0) throw new DeletionStoppedException($"Nothing was deleted: {string.Join(", ", old)} did not sync in the last hour. Select Sync all, then try again.");
    }

    private static async Task<List<FileRecord>> FindRecycledAsync(AppDbContext db)
    {
        var root = await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.RootScanFolder).FirstOrDefaultAsync();
        if (string.IsNullOrWhiteSpace(root)) return [];
        // Only what can be in a bin (see IsRecycleBin), instead of every file.
        var files = await db.FileRecords.AsNoTracking().Where(f => f.LastScanned != FileRecord.Gone && (EF.Functions.Like(f.FilePath, "%recycle%") || EF.Functions.Like(f.FilePath, "%trash%"))).ToListAsync();
        return FindRecycled(files, Path.GetFullPath(root));
    }

    public static List<FileRecord> FindRecycled(IEnumerable<FileRecord> files, string root) =>
        files.Where(f => f.Identity != null && IsRecycled(root, f.FilePath)).ToList();

    private static bool IsRecycled(string root, string path) => Parts(Path.GetRelativePath(root, path)).SkipLast(1).Any(IsRecycleBin);

    /// <summary>Radarr, Sonarr and qBit Manage date a file when they put it there, because they empty the bin by that date.</summary>
    internal static DateTime? RecycledAt(string root, string path)
    {
        if (!IsRecycled(root, path)) return null;
        try { return File.GetLastWriteTimeUtc(path) is { Year: > 1970 } at ? at : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // Such as .RecycleBin, $RECYCLE.BIN, #recycle and .Trash-1000.
    internal static bool IsRecycleBin(string folder) => folder[0] is '.' or '$' or '#'
        && (folder[1..].StartsWith("recycle", StringComparison.OrdinalIgnoreCase) || folder[1..].StartsWith("trash", StringComparison.OrdinalIgnoreCase));

    private static async Task<List<FileRecord>> FindAsync(AppDbContext db, IEnumerable<string> alsoKnown)
    {
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1);
        // Without qBittorrent every download would be listed, and without Plex the whole library.
        if (config?.FileScannerLastSync == null || config.PlexLastSync == null || string.IsNullOrWhiteSpace(config.RootScanFolder)
            || await db.QbittorrentInstances.AnyAsync(i => i.LastSync == null) || !await db.TorrentRecords.AnyAsync()) return [];

        var plex = await db.PlexMovieFileRecords.Select(f => f.FilePath).ToListAsync();
        plex.AddRange(await db.PlexEpisodeFileRecords.Select(f => f.FilePath).ToListAsync());
        var known = plex.ToList();
        known.AddRange(await db.RadarrMovieRecords.Where(m => m.FilePath != null).Select(m => m.FilePath!).ToListAsync());
        known.AddRange(await db.SonarrEpisodeRecords.Where(e => e.FilePath != null).Select(e => e.FilePath!).ToListAsync());
        known.AddRange(await db.TorrentFileRecords.Select(f => f.Name).ToListAsync());
        // The folder of a torrent also covers a file that it does not list.
        foreach (var torrent in await db.TorrentRecords.Select(t => new { t.Name, t.ContentPath }).ToListAsync()) known.AddRange([torrent.Name, torrent.ContentPath]);
        known.AddRange(alsoKnown);
        // Extras are not listed by any app, so everything in the folder of a title is known.
        known.AddRange(await db.RadarrMovieRecords.Select(m => m.Path).ToListAsync());
        known.AddRange(await db.SonarrSeriesRecords.Select(s => s.Path).ToListAsync());
        var libraries = await db.PlexLibraryRecords.ToListAsync();
        known.AddRange(TitleFolders(plex, libraries.SelectMany(FoldersOf)));
        // Only the titles of movie and show libraries are synced, so all of another library is known.
        known.AddRange(libraries.Where(l => l.Type.ToLowerInvariant() is not ("movie" or "show")).SelectMany(FoldersOf));
        return Find(await db.FileRecords.Where(f => f.LastScanned != FileRecord.Gone).ToListAsync(), known, Path.GetFullPath(config.RootScanFolder));
    }

    private static string[] FoldersOf(PlexLibraryRecord library) => library.Folders?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>The folder right below a library, for the files that have one.</summary>
    public static HashSet<string> TitleFolders(IEnumerable<string> files, IEnumerable<string> libraries)
    {
        var folders = libraries.Select(Parts).OrderByDescending(f => f.Length).ToList();
        // One library can be inside of another.
        return files.Select(Parts).Select(file => folders.Find(f => file.Length > f.Length && file.Take(f.Length).SequenceEqual(f, StringComparer.OrdinalIgnoreCase)) is { } folder && file.Length > folder.Length + 1 ? file[folder.Length] : null)
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <param name="known">Paths and names, as any app calls them.</param>
    public static List<FileRecord> Find(IReadOnlyCollection<FileRecord> files, IEnumerable<string> known, string root, long minSize = MinSize)
    {
        // Each app has the files under other folders, so a file or folder with the same name is enough.
        var names = known.Select(p => Parts(p).LastOrDefault()).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = files.Select(f => (File: f, Parts: Parts(Path.GetRelativePath(root, f.FilePath)))).Where(f => f.Parts.Length > 0).ToList();
        bool IsKnown(string[] parts) => parts.Any(names.Contains) || names.Contains(WithoutUnfinished(parts[^1]));

        // Other folders under the root, such as photos, are not for these apps.
        var folders = all.Where(f => f.Parts.Length > 1 && names.Contains(f.Parts[^1])).Select(f => f.Parts[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.Where(f => f.File.Identity != null).GroupBy(f => f.File.Identity!)
            // Every name of the file has to be here, or deleting these would free nothing.
            .Where(g => g.Count() >= g.Max(f => f.File.HardlinkCount) && g.First().File.Size >= minSize
                && g.All(f => f.Parts.Length > 1 && folders.Contains(f.Parts[0]) && !IsKnown(f.Parts) && !f.Parts.SkipLast(1).Any(IsLeftAlone)
                    && MediaMatchingService.VideoExtensions.Contains(Path.GetExtension(f.Parts[^1]))))
            .SelectMany(g => g.Select(f => f.File)).ToList();
    }

    // Recycle bins empty themselves, and what someone uploads is theirs to keep.
    private static bool IsLeftAlone(string folder) => folder[0] is '.' or '$' or '#' || folder.Contains("upload", StringComparison.OrdinalIgnoreCase);

    private static string WithoutUnfinished(string name) => name.EndsWith(".!qB", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>The files of one folder are one line, and the names of one file always go together.</summary>
    public static List<UnknownFile> Group(List<FileRecord> files) => files.GroupBy(f => f.Identity)
        .GroupBy(g => Path.GetDirectoryName(g.OrderBy(f => f.FilePath, StringComparer.Ordinal).First().FilePath)!)
        .SelectMany(folder => folder.Count() > 1 && LooksLikeRelease(folder) ? [folder.ToList()] : folder.Select(g => new List<IGrouping<string?, FileRecord>> { g }).ToList())
        .Select(g => new UnknownFile(g.Count == 1 ? Path.GetFileName(g[0].First().FilePath) : NameOf(Path.GetDirectoryName(g[0].OrderBy(f => f.FilePath, StringComparer.Ordinal).First().FilePath)!),
            [.. g.SelectMany(f => f).Select(f => f.FilePath).Order(StringComparer.Ordinal)], g.Sum(f => f.Count() >= f.Max(x => x.HardlinkCount) ? f.First().Allocated : 0), RecycledAt: g.SelectMany(f => f).Max(f => f.RecycledAt)))
        .OrderByDescending(f => f.Size).ToList();

    // Not a folder that holds many downloads, such as torrents/movies-4k. The files of a release start like its folder.
    private static bool LooksLikeRelease(IGrouping<string, IGrouping<string?, FileRecord>> folder)
    {
        static string FirstWord(string path) => Path.GetFileName(path).Split(['.', ' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return IsSeason(folder.Key) || folder.All(files => files.Any(f => FirstWord(f.FilePath).Equals(FirstWord(folder.Key), StringComparison.OrdinalIgnoreCase)));
    }

    // Such as Season 1 and Saison 01, which say nothing without the show.
    private static bool IsSeason(string folder) => Path.GetFileName(folder).Split(' ') is [var word, var number] && int.TryParse(number, out _)
        && (word.Equals("Season", StringComparison.OrdinalIgnoreCase) || word.Equals("Saison", StringComparison.OrdinalIgnoreCase));

    private static string NameOf(string folder) => IsSeason(folder) ? $"{Path.GetFileName(Path.GetDirectoryName(folder))} · {Path.GetFileName(folder)}" : Path.GetFileName(folder);

    private static string[] Parts(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
}
