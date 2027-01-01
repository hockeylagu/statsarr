using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Services;

/// <param name="Managed">The copy that stays, which Radarr or Sonarr manages.</param>
public record LeftoverCopy(FileRecord File, FileRecord Managed);

/// <summary>
/// Second copies that only Plex knows, such as an episode that was there before its season pack.
/// Two files for one title are often wanted, so there are strict conditions: Radarr or Sonarr manages another copy in the same quality
/// that is on the disk, no torrent has this one, and it has no hardlink.
/// </summary>
public static class LeftoverCopies
{
    private record PlexFile(string Title, string Path, long Size, string Resolution);

    /// <param name="torrents">Paths and names, as qBittorrent calls them.</param>
    public static async Task<List<LeftoverCopy>> FindAsync(AppDbContext db, IEnumerable<string> torrents)
    {
        var plex = await db.PlexMovieFileRecords.Where(f => !f.IsGone).Select(f => new PlexFile("m" + f.PlexMovieRecordId, f.FilePath, f.Size, f.Resolution)).ToListAsync();
        plex.AddRange(await db.PlexEpisodeFileRecords.Where(f => !f.IsGone).Select(f => new PlexFile("e" + f.PlexEpisodeRecordId, f.FilePath, f.Size, f.Resolution)).ToListAsync());
        var titles = plex.GroupBy(f => f.Title).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToList());
        if (titles.Count == 0) return [];

        var managed = (await db.RadarrMovieRecords.Where(m => m.FilePath != null).Select(m => m.FilePath!).ToListAsync())
            .Concat(await db.SonarrEpisodeRecords.Where(e => e.FilePath != null).Select(e => e.FilePath!).ToListAsync()).Select(NameOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var downloads = torrents.Select(NameOf).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // One file can be several episodes, and then each of them needs another copy.
        var candidates = plex.GroupBy(f => f.Path).Where(g => !managed.Contains(NameOf(g.Key)) && !MediaPath.Parts(g.Key).Any(downloads.Contains))
            .Select(g => (File: g.First(), Others: g.Select(f => titles.GetValueOrDefault(f.Title, []).FirstOrDefault(o =>
                managed.Contains(NameOf(o.Path)) && o.Resolution == f.Resolution && !AreParts(o.Path, f.Path))).ToList()))
            .Where(c => c.Others.All(o => o != null)).ToList();
        if (candidates.Count == 0) return [];

        var sizes = candidates.SelectMany(c => c.Others.Select(o => o!.Size).Append(c.File.Size)).Distinct().ToArray();
        var disk = (await db.FileRecords.Where(f => f.LastScanned != FileRecord.Gone && f.Identity != null && EF.Parameter(sizes).Contains(f.Size)).ToListAsync())
            .ToLookup(f => (NameOf(f.FilePath).ToLowerInvariant(), f.Size));
        List<FileRecord> OnDisk(PlexFile file) => [.. disk[(NameOf(file.Path).ToLowerInvariant(), file.Size)]];

        var found = new List<LeftoverCopy>();
        foreach (var (file, others) in candidates)
        {
            // Two files with this name: no telling which of them Plex has.
            if (OnDisk(file) is not [{ HardlinkCount: 1 } copy] || others.Any(o => OnDisk(o!).Count == 0)) continue;
            var stays = OnDisk(others[0]!)[0];
            if (stays.Identity != copy.Identity) found.Add(new(copy, stays));
        }
        return found;
    }

    private static string NameOf(string path) => MediaPath.Parts(path).LastOrDefault() ?? "";

    /// <summary>Part 1 and part 2 of one title are not two copies. Their names only differ in a number.</summary>
    private static bool AreParts(string one, string other)
    {
        static string WithoutNumbers(string path) => string.Concat(NameOf(path).Where(c => !char.IsDigit(c)));
        return WithoutNumbers(one).Equals(WithoutNumbers(other), StringComparison.OrdinalIgnoreCase);
    }
}
