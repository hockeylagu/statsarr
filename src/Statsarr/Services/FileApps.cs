using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>Which apps use each scanned file. The names of one file, such as a download and its hardlink in the library, have the same apps.</summary>
public class FileApps(IDbContextFactory<AppDbContext> factory)
{
    /// <summary>The names of the apps by the id of the file, without the files that no app has. Reads nothing from the disk.</summary>
    public Task<Dictionary<int, string[]>> LoadAsync() => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync();
        var plex = await db.PlexMovieFileRecords.Select(f => f.FilePath).ToListAsync();
        plex.AddRange(await db.PlexEpisodeFileRecords.Select(f => f.FilePath).ToListAsync());
        var apps = new (string Name, HashSet<string> Files)[]
        {
            ("Plex", EndsOf(plex)),
            ("Radarr", EndsOf(await db.RadarrMovieRecords.Where(m => m.FilePath != null).Select(m => m.FilePath!).ToListAsync())),
            ("Sonarr", EndsOf(await db.SonarrEpisodeRecords.Where(e => e.FilePath != null).Select(e => e.FilePath!).ToListAsync())),
            ("qBittorrent", EndsOf(await db.TorrentFileRecords.Select(f => f.TorrentRecord.SavePath + "/" + f.Name).ToListAsync()))
        };

        var files = await db.FileRecords.Where(f => f.LastScanned != FileRecord.Gone).Select(f => new { f.Id, f.FilePath, f.Identity }).ToListAsync();
        var found = new Dictionary<int, string[]>();
        foreach (var names in files.GroupBy(f => f.Identity ?? $"{f.Id}"))
        {
            var ends = names.Select(f => EndOf(f.FilePath)).ToList();
            string[] used = [.. apps.Where(a => ends.Any(a.Files.Contains)).Select(a => a.Name)];
            if (used.Length == 0) continue;
            foreach (var file in names) found[file.Id] = used;
        }
        return found;
    });

    private static HashSet<string> EndsOf(IEnumerable<string> paths) => paths.Select(EndOf).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // Each app has the files under another folder (/data/tv in Plex, /data/media/tv in Sonarr), so only the last folder and the name are compared.
    private static string EndOf(string path)
    {
        path = path.Replace('\\', '/');
        var name = path.LastIndexOf('/');
        return name <= 0 ? path : path[(path.LastIndexOf('/', name - 1) + 1)..];
    }
}
