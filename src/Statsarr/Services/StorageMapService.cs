using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Where a file belongs. Season is null for a movie, and the year when the title says enough.</summary>
public record MediaPlace(string Key, string Title, int? Year, int? Season, StorageService? Service = null);

/// <summary>Arranges the media on the disk by title, season and file, with the same totals as the storage bar.</summary>
public class StorageMapService(IDbContextFactory<AppDbContext> factory)
{
    public async Task<StorageNode> LoadAsync(string rootName, IReadOnlyList<MediaFile> files, StorageBreakdown? breakdown, IReadOnlyList<MatchedMediaRecord> matches)
    {
        using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var movies = await db.PlexMovieFileRecords
            .Select(f => new { f.FilePath, f.Movie!.PlexKey, f.Movie.Title, f.Movie.Year, f.Movie.TmdbId }).ToListAsync();
        var episodes = await (from f in db.PlexEpisodeFileRecords
            join show in db.PlexShowRecords on f.Episode!.ShowPlexKey equals show.PlexKey
            select new { f.FilePath, show.PlexKey, show.Title, show.TvdbId, f.Episode!.SeasonNumber }).ToListAsync();
        var radarr = await db.RadarrInstances.OrderBy(i => i.Id).Select(i => new { i.Id, i.Name }).ToListAsync();
        var sonarr = await db.SonarrInstances.OrderBy(i => i.Id).Select(i => new { i.Id, i.Name }).ToListAsync();
        var radarrFiles = await db.RadarrMovieRecords.Where(m => m.FilePath != null)
            .Select(m => new { Path = m.FilePath!, m.RadarrInstanceId }).ToListAsync();
        var sonarrFiles = await db.SonarrEpisodeRecords.Where(e => e.FilePath != null)
            .Select(e => new { Path = e.FilePath!, e.Series!.SonarrInstanceId }).ToListAsync();
        var radarrFolders = await db.RadarrMovieRecords.Select(m => new { m.Path, m.RadarrInstanceId }).ToListAsync();
        var sonarrFolders = await db.SonarrSeriesRecords.Select(s => new { s.Path, s.SonarrInstanceId }).ToListAsync();
        var names = await MovieNames.LoadAsync(db);
        return await Task.Run(() =>
        {
            var movieService = ServiceOf(radarrFiles.Select(f => (f.Path, f.RadarrInstanceId)), radarrFolders.Select(f => (f.Path, f.RadarrInstanceId)),
                radarr.Select((r, i) => (r.Id, new StorageService(r.Name, ColorHelper.Instance("radarr", i)))));
            var showService = ServiceOf(sonarrFiles.Select(f => (f.Path, f.SonarrInstanceId)), sonarrFolders.Select(f => (f.Path, f.SonarrInstanceId)),
                sonarr.Select((s, i) => (s.Id, new StorageService(s.Name, ColorHelper.Instance("sonarr", i)))));
            // The same title can sit in several Plex libraries.
            var places = new Dictionary<(string, bool), MediaPlace>();
            foreach (var m in movies)
                places.TryAdd((m.FilePath, true), new(m.TmdbId > 0 ? $"tmdb:{m.TmdbId}" : m.PlexKey, m.Title, names.AreShared(m.Title) ? m.Year : null, null, movieService(m.FilePath)));
            foreach (var e in episodes)
                places.TryAdd((e.FilePath, false), new(e.TvdbId > 0 ? $"tvdb:{e.TvdbId}" : e.PlexKey, e.Title, null, e.SeasonNumber, showService(e.FilePath)));
            var unlinked = matches.Where(m => DashboardFilter.Includes(m, "torrent-only")).Select(m => (m.Title, m.FileName, m.TotalSize));
            return Build(rootName, files, f => places.GetValueOrDefault((f.Path, f.IsMovie)), unlinked,
                breakdown is { ExceedsUsed: false } b ? b.Other : 0);
        });
    }

    private static readonly StorageService Unmanaged = new("Not in Radarr or Sonarr", "var(--app-other)");

    /// <summary>Plex and the services see the same file under different mounts, so compare the paths from the end.
    /// An extra copy that the service does not list belongs to the service of its title folder.</summary>
    public static Func<string, StorageService> ServiceOf(IEnumerable<(string Path, int Instance)> files,
        IEnumerable<(string Path, int Instance)> folders, IEnumerable<(int Id, StorageService Service)> instances)
    {
        var services = instances.ToDictionary(i => i.Id, i => i.Service);
        // A title folder with the folder above it, such as "movies-4k/Heat (1995)".
        var byFolder = folders.Select(f => (Parts: Split(f.Path), f.Instance)).Where(f => f.Parts.Length > 1)
            .DistinctBy(f => (f.Parts[^2], f.Parts[^1])).ToDictionary(f => (f.Parts[^2], f.Parts[^1]), f => f.Instance);
        var byName = files.Distinct().ToLookup(f => FileName(f.Path));
        return path =>
        {
            var parts = Split(path);
            var best = byName[FileName(path)].OrderByDescending(f => Split(f.Path).Reverse().Zip(parts.Reverse()).TakeWhile(p => p.First == p.Second).Count())
                .FirstOrDefault();
            var instance = best.Path != null ? best.Instance
                : parts.Zip(parts.Skip(1)).Select(p => byFolder.GetValueOrDefault((p.First, p.Second))).FirstOrDefault(i => i != 0);
            return services.GetValueOrDefault(instance, Unmanaged);
        };
    }

    public static StorageNode Build(string rootName, IEnumerable<MediaFile> files, Func<MediaFile, MediaPlace?> placeOf,
        IEnumerable<(string Name, string File, long Size)> unlinked, long other)
    {
        var root = new StorageNode(rootName, StorageKind.Other);
        AddTitles("Movies", StorageKind.Movies, files.Where(f => f.IsMovie));
        AddTitles("Shows", StorageKind.Shows, files.Where(f => !f.IsMovie));
        var downloads = unlinked.ToList();
        if (downloads.Count > 0)
        {
            var group = root.Add("Downloads not in library", kind: StorageKind.Unlinked);
            foreach (var same in downloads.GroupBy(d => d.Name))
            {
                // Two releases of one title would look like the same download twice.
                var groups = same.Select(d => ReleaseName.GroupOf(d.File)).ToList();
                var telling = groups.All(g => g != null) && groups.Distinct().Count() == groups.Count;
                foreach (var ((name, file, size), by) in same.Zip(groups))
                    group.Add(groups.Count == 1 ? name : telling ? $"{name} · {by}" : file, size, search: file);
            }
        }
        if (other > 0) root.Add("Other (estimate)", other);
        root.Sort();
        return root;

        void AddTitles(string name, StorageKind kind, IEnumerable<MediaFile> media)
        {
            var titles = media.Select(f => (File: f, Place: placeOf(f) ?? new(f.Path, FileName(f.Path), null, null, Unmanaged)))
                .GroupBy(f => f.Place.Key).ToList();
            if (titles.Count == 0) return;
            var category = root.Add(name, kind: kind);
            foreach (var title in titles)
            {
                var place = title.First().Place;
                var label = place.Year > 0 && !place.Title.EndsWith($"({place.Year})") ? $"{place.Title} ({place.Year})" : place.Title;
                if (title.Count() == 1 && place.Season == null)
                {
                    category.Add(label, title.First().File.Size, search: place.Title, service: place.Service);
                    continue;
                }
                var node = category.Add(label, search: place.Title);
                foreach (var season in title.GroupBy(f => f.Place.Season))
                {
                    var folder = season.Key is { } number ? node.Add(number == 0 ? "Specials" : $"Season {number:00}") : node;
                    foreach (var (file, at) in season) folder.Add(FileName(file.Path), file.Size, service: at.Service);
                }
            }
        }
    }

    private static string[] Split(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

    private static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}
