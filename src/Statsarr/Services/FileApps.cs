using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <param name="Apps">The names of the apps that have it.</param>
/// <param name="Link">Opens its title in Library. Null when that is not one title, such as for a game or the cover of a collection.</param>
public record FileUse(string[] Apps, string? Link)
{
    public static readonly FileUse None = new([], null);
}

/// <summary>What each scanned file is for. The names of one file, such as a download and its hardlink in the library, are for the same.</summary>
public class FileApps(IDbContextFactory<AppDbContext> factory)
{
    private sealed record Source(string App, List<(string Path, int Id)> Files, Func<int, TitleRef?> TitleOf);
    private sealed record TitleRef(string Name, string Key);
    private sealed record Match(Source Source, string Path, int Id);

    /// <summary>By the id of the file, without the files that no app has. Reads nothing from the disk.</summary>
    public Task<Dictionary<int, FileUse>> LoadAsync() => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync();
        var sources = await LoadSourcesAsync(db);
        var files = await db.FileRecords.Select(f => new { f.Id, f.FilePath, f.Identity, IsGone = f.LastScanned == FileRecord.Gone }).ToListAsync();
        var byEnd = files.ToLookup(f => EndOf(f.FilePath), StringComparer.OrdinalIgnoreCase);
        // Every disc has a BDMV/STREAM/00001.m2ts, so a file of an app is the scanned one with the most folders in common.
        var matches = sources.SelectMany(s => s.Files.SelectMany(f => Closest(byEnd[EndOf(f.Path)], x => x.FilePath, f.Path).Select(x => (x.Id, Match: new Match(s, f.Path, f.Id)))))
            .ToLookup(m => m.Id, m => m.Match);

        var found = new Dictionary<int, FileUse>();
        foreach (var names in files.Where(f => !f.IsGone).GroupBy(f => f.Identity ?? $"{f.Id}"))
        {
            var known = sources.Where(s => names.Any(f => matches[f.Id].Any(m => m.Source == s))).ToList();
            if (known.Count == 0) continue;
            var title = known.SelectMany(s => names.Select(f => TitleOf(f.FilePath, matches[f.Id].Where(m => m.Source == s)))).FirstOrDefault(t => t != null);
            var use = new FileUse([.. known.Select(s => s.App).Distinct()], title == null ? null : TitleLink.Cleanup(title.Name, title.Key));
            foreach (var file in names) found[file.Id] = use;
        }
        return found;
    });

    /// <summary>None when other files fit as well and are for another title.</summary>
    private static TitleRef? TitleOf(string path, IEnumerable<Match> matches)
    {
        var closest = Closest(matches, m => m.Path, path);
        var titles = closest.Select(m => m.Source.TitleOf(m.Id)).OfType<TitleRef>().DistinctBy(t => t.Key).ToList();
        return titles.Count > 1 && closest.DistinctBy(m => string.Join('/', Parts(m.Path)), StringComparer.OrdinalIgnoreCase).Count() > 1 ? null : titles.FirstOrDefault();
    }

    /// <summary>The files, of those with the same end, that have the most folders in common with the path.</summary>
    private static List<T> Closest<T>(IEnumerable<T> files, Func<T, string> pathOf, string path)
    {
        var all = files.ToList();
        if (all.Count < 2) return all;
        var parts = Parts(path);
        return all.GroupBy(f => Parts(pathOf(f)).Reverse().Zip(parts.Reverse()).TakeWhile(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase)).Count()).MaxBy(g => g.Key)!.ToList();
    }

    /// <summary>The files of each app, with the surest way to the title first.</summary>
    private static async Task<Source[]> LoadSourcesAsync(AppDbContext db)
    {
        var titles = await db.Titles.OrderBy(t => t.SortOrder).Select(t => new
        {
            t.Id, t.FileName, t.StableKey, t.PlexMovieFileId, t.PlexEpisodeFileId, t.RadarrMovieId, t.SonarrEpisodeId, t.TorrentId, t.TorrentFileId, t.LinkedTorrentIdsJson, t.FileTorrentIdsJson
        }).ToListAsync();
        var parts = await db.TitleFiles.Select(f => new { f.TitleId, f.PlexEpisodeFileId, f.SonarrEpisodeId, f.TorrentId, f.TorrentFileId, f.LinkedTorrentIdsJson }).ToListAsync();
        var refs = titles.ToDictionary(t => t.Id, t => new TitleRef(t.FileName, t.StableKey));

        Func<int, TitleRef?> By(IEnumerable<(int? Id, int Title)> links)
        {
            var byId = links.Where(l => l.Id != null).ToLookup(l => l.Id!.Value, l => refs.GetValueOrDefault(l.Title));
            return id => byId[id].FirstOrDefault(t => t != null);
        }
        var torrentFile = By(titles.Select(t => (t.TorrentFileId, t.Id)).Concat(parts.Select(p => (p.TorrentFileId, p.TitleId))));
        var ofTorrent = titles.SelectMany(t => Ids(t.LinkedTorrentIdsJson, t.TorrentId).Concat(Ids(t.FileTorrentIdsJson)).Select(id => (Id: id, Title: t.Id)))
            .Concat(parts.SelectMany(p => Ids(p.LinkedTorrentIdsJson, p.TorrentId).Select(id => (Id: id, Title: p.TitleId))))
            .ToLookup(l => l.Id, l => refs.GetValueOrDefault(l.Title));

        var torrents = await db.TorrentFileRecords.Select(f => new { f.Id, f.TorrentRecordId, Path = f.TorrentRecord.SavePath + "/" + f.Name }).ToListAsync();
        var torrentOf = torrents.ToDictionary(f => f.Id, f => f.TorrentRecordId);
        // A torrent can hold several titles. Then only a file that is linked itself says which one.
        TitleRef? TorrentTitle(int file) => torrentFile(file) ?? (ofTorrent[torrentOf[file]].OfType<TitleRef>().DistinctBy(t => t.Key).Take(2).ToList() is [var only] ? only : null);

        return
        [
            new("Plex", [.. (await db.PlexMovieFileRecords.Select(f => new { f.FilePath, f.Id }).ToListAsync()).Select(f => (f.FilePath, f.Id))], By(titles.Select(t => (t.PlexMovieFileId, t.Id)))),
            new("Plex", [.. (await db.PlexEpisodeFileRecords.Select(f => new { f.FilePath, f.Id }).ToListAsync()).Select(f => (f.FilePath, f.Id))],
                By(titles.Select(t => (t.PlexEpisodeFileId, t.Id)).Concat(parts.Select(p => (p.PlexEpisodeFileId, p.TitleId))))),
            new("Radarr", [.. (await db.RadarrMovieRecords.Where(m => m.FilePath != null).Select(m => new { m.FilePath, m.Id }).ToListAsync()).Select(m => (m.FilePath!, m.Id))], By(titles.Select(t => (t.RadarrMovieId, t.Id)))),
            new("Sonarr", [.. (await db.SonarrEpisodeRecords.Where(e => e.FilePath != null).Select(e => new { e.FilePath, e.Id }).ToListAsync()).Select(e => (e.FilePath!, e.Id))],
                By(titles.Select(t => (t.SonarrEpisodeId, t.Id)).Concat(parts.Select(p => (p.SonarrEpisodeId, p.TitleId))))),
            new("qBittorrent", [.. torrents.Select(f => (f.Path, f.Id))], TorrentTitle)
        ];
    }

    private static IEnumerable<int> Ids(string? json, int? one = null)
    {
        IEnumerable<int> ids = json == null ? [] : JsonSerializer.Deserialize<int[]>(json)!;
        return one is { } id ? ids.Append(id) : ids;
    }

    // Each app has the files under another folder (/data/tv in Plex, /data/media/tv in Sonarr), so at least the last folder and the name are the same.
    private static string EndOf(string path) => string.Join('/', Parts(path).TakeLast(2));

    // The save path of a torrent can end with a slash, which gives two of them before the name.
    private static string[] Parts(string path) => path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
}
