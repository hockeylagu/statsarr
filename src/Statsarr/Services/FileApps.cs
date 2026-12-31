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
    private sealed record Source(string App, ILookup<string, int> Files, Func<int, TitleRef?> TitleOf);
    private sealed record TitleRef(string Name, string Key);

    /// <summary>By the id of the file, without the files that no app has. Reads nothing from the disk.</summary>
    public Task<Dictionary<int, FileUse>> LoadAsync() => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync();
        var sources = await LoadSourcesAsync(db);
        var files = await db.FileRecords.Where(f => f.LastScanned != FileRecord.Gone).Select(f => new { f.Id, f.FilePath, f.Identity }).ToListAsync();
        var found = new Dictionary<int, FileUse>();
        foreach (var names in files.GroupBy(f => f.Identity ?? $"{f.Id}"))
        {
            var ends = names.Select(f => EndOf(f.FilePath)).ToList();
            var known = sources.Select(s => (Source: s, Ids: ends.SelectMany(e => s.Files[e]).ToList())).Where(s => s.Ids.Count > 0).ToList();
            if (known.Count == 0) continue;
            var title = known.SelectMany(s => s.Ids.Select(s.Source.TitleOf)).FirstOrDefault(t => t != null);
            var use = new FileUse([.. known.Select(s => s.Source.App).Distinct()], title == null ? null : TitleLink.Cleanup(title.Name, title.Key));
            foreach (var file in names) found[file.Id] = use;
        }
        return found;
    });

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
            new("Plex", ByEnd((await db.PlexMovieFileRecords.Select(f => new { f.FilePath, f.Id }).ToListAsync()).Select(f => (f.FilePath, f.Id))), By(titles.Select(t => (t.PlexMovieFileId, t.Id)))),
            new("Plex", ByEnd((await db.PlexEpisodeFileRecords.Select(f => new { f.FilePath, f.Id }).ToListAsync()).Select(f => (f.FilePath, f.Id))),
                By(titles.Select(t => (t.PlexEpisodeFileId, t.Id)).Concat(parts.Select(p => (p.PlexEpisodeFileId, p.TitleId))))),
            new("Radarr", ByEnd((await db.RadarrMovieRecords.Where(m => m.FilePath != null).Select(m => new { m.FilePath, m.Id }).ToListAsync()).Select(m => (m.FilePath!, m.Id))), By(titles.Select(t => (t.RadarrMovieId, t.Id)))),
            new("Sonarr", ByEnd((await db.SonarrEpisodeRecords.Where(e => e.FilePath != null).Select(e => new { e.FilePath, e.Id }).ToListAsync()).Select(e => (e.FilePath!, e.Id))),
                By(titles.Select(t => (t.SonarrEpisodeId, t.Id)).Concat(parts.Select(p => (p.SonarrEpisodeId, p.TitleId))))),
            new("qBittorrent", ByEnd(torrents.Select(f => (f.Path, f.Id))), TorrentTitle)
        ];
    }

    private static IEnumerable<int> Ids(string? json, int? one = null)
    {
        IEnumerable<int> ids = json == null ? [] : JsonSerializer.Deserialize<int[]>(json)!;
        return one is { } id ? ids.Append(id) : ids;
    }

    private static ILookup<string, int> ByEnd(IEnumerable<(string Path, int Id)> files) => files.ToLookup(f => EndOf(f.Path), f => f.Id, StringComparer.OrdinalIgnoreCase);

    // Each app has the files under another folder (/data/tv in Plex, /data/media/tv in Sonarr), so only the last folder and the name are compared.
    private static string EndOf(string path)
    {
        path = path.Replace('\\', '/');
        var name = path.LastIndexOf('/');
        return name <= 0 ? path : path[(path.LastIndexOf('/', name - 1) + 1)..];
    }
}
