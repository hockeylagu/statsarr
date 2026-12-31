using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>One line of what was cleaned up. The seasons of a show are one title.</summary>
/// <param name="Key">Identity of the title, as in <see cref="CleanupRecord.StableKey"/>.</param>
public sealed record CleanedTitle(string Key, string Title, int Seasons, string? Reason, DateTime Date, long Bytes, CleanedState State)
{
    /// <summary>Those of a period. One whose space is not free yet stays on top until it is.</summary>
    public static List<CleanedTitle> Since(IEnumerable<CleanedTitle> titles, DateTime start) =>
        [.. titles.Where(t => t.State != CleanedState.Freed || t.Date >= start).OrderBy(t => t.State == CleanedState.Freed)];

    public static string Summary(IReadOnlyCollection<CleanedTitle> titles)
    {
        var freed = titles.Where(t => t.State == CleanedState.Freed).ToList();
        return freed.Count > 0 ? $"{FormattingHelper.Count(freed.Count, "title")} · {FormattingHelper.FormatSize(freed.Sum(t => t.Bytes))}" : $"{titles.Count:N0} waiting";
    }
}

public enum CleanedState { Freed, StillOnDisk, WaitingForScan }

/// <summary>
/// Keeps what became of the titles marked for deletion. One counts when no app has it any more and a file scan
/// finds none of its files, under any name, so a seeding torrent, a recycle bin or a failed sync never counts as freed space.
/// </summary>
public partial class CleanupHistory(IDbContextFactory<AppDbContext> factory, AppPaths paths, ILogger<CleanupHistory> logger)
{
    // Two pages can calculate the matches at once.
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>A file on disk. <paramref name="Names"/> are all the names it has, in the library and in downloads.</summary>
    public sealed record TrackedFile(string Id, long Size, long Allocated, List<string> Names)
    {
        public bool IsSameAs(TrackedFile other) => Id == other.Id || Size == other.Size && Names.Intersect(other.Names, StringComparer.OrdinalIgnoreCase).Any();
    }

    /// <summary>These groups of titles, and the others with a file that is remembered together with one of theirs.</summary>
    public async Task<int[]> WithSharedFilesAsync(int[] groups, CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var open = (await db.CleanupRecords.AsNoTracking().Where(r => r.FreedAt == null).ToListAsync(ct)).Select(NamesOf).ToList();
        if (open.Count == 0) return groups;
        var names = open.SelectMany(n => n).ToArray();
        var found = await db.Titles.Where(t => EF.Parameter(names).Contains(EF.Functions.Collate(t.FileName, "NOCASE"))).Select(t => new { t.FileName, t.GroupId })
            .Concat(db.TitleFiles.Where(f => EF.Parameter(names).Contains(EF.Functions.Collate(f.FileName, "NOCASE"))).Join(db.Titles, f => f.TitleId, t => t.Id, (f, t) => new { f.FileName, t.GroupId }))
            .ToListAsync(ct);
        var byName = found.ToLookup(f => f.FileName, f => f.GroupId, StringComparer.OrdinalIgnoreCase);
        return [.. open.Select(n => n.SelectMany(name => byName[name]).ToHashSet()).Where(g => g.Overlaps(groups)).SelectMany(g => g).Union(groups)];
    }

    private static List<string> NamesOf(CleanupRecord record) => [.. Read(record).SelectMany(f => f.Names).Append(record.FileName).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Compares the marked titles with the current matches and the last file scan.</summary>
    /// <param name="all">These are all the titles. If not, only a choice changed, so nothing is gone from the disk because of it.</param>
    public async Task UpdateAsync(List<MatchedMediaEntry> entries, bool all = true, CancellationToken ct = default)
    {
        await Lock.WaitAsync(ct);
        try
        {
            using var db = await factory.CreateDbContextAsync(ct);
            var open = await db.CleanupRecords.Where(r => r.FreedAt == null).ToListAsync(ct);
            var marked = entries.Where(e => e.RetentionPolicy == RetentionPolicyType.Delete && e.IsDownloaded).ToList();
            if (open.Count == 0 && marked.Count == 0) return;
            if ((await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct))?.FilesAsOf is not { } scannedAt) return;
            // The size finds the few files of the marked titles, with all their other names.
            var sizes = all ? [] : marked.SelectMany(AllocationVerifier.Leaves).Select(AllocationVerifier.SizeOf).OfType<long>().Distinct().ToArray();
            var scanned = await db.FileRecords.AsNoTracking().Where(f => all || EF.Parameter(sizes).Contains(f.Size)).Select(f => new FileRecord
            {
                Id = f.Id, FilePath = f.FilePath, Size = f.Size, Identity = f.Identity, Allocated = f.Allocated, HardlinkCount = f.HardlinkCount
            }).ToListAsync(ct);
            if (all && scanned.Count == 0) return;

            var alreadyGone = open.Where(r => r.GoneAt != null).ToHashSet();
            Settle(db, open, entries, scanned, scannedAt, all);
            if (marked.Count > 0) Remember(db, open.Where(r => db.Entry(r).State != EntityState.Deleted && r.FreedAt == null).ToList(), marked, new(scanned.Where(f => f.Identity != null).ToList(), await paths.GetAsync(ct)));
            await db.SaveChangesAsync(ct);
            foreach (var record in open.Where(r => r.FreedAt != null || r.GoneAt != null && !alreadyGone.Contains(r)))
                logger.LogInformation("Cleaned up: {Title}{Season}, {Result}", record.Title, record.Season is { } season ? $" - Season {season:D2}" : "",
                    record.FreedAt != null ? $"{FormattingHelper.FormatSize(record.FreedBytes)} freed" : "its space is not free yet");
        }
        finally
        {
            Lock.Release();
        }
    }

    // Finds out which titles are gone, which are still there and which were unmarked.
    private static void Settle(AppDbContext db, List<CleanupRecord> open, List<MatchedMediaEntry> entries, List<FileRecord> scanned, DateTime scannedAt, bool all)
    {
        if (open.Count == 0) return;
        var leaves = entries.SelectMany(e => AllocationVerifier.Leaves(e).Select(l => (Leaf: l, Entry: e))).ToLookup(x => x.Leaf.FileName, StringComparer.OrdinalIgnoreCase);
        var titles = entries.ToLookup(e => TitleKeys.Of(e).First());
        var identities = scanned.Where(f => f.Identity != null).Select(f => (f.Identity!, f.Size)).ToHashSet();
        var names = scanned.Select(f => (NameOf(f.FilePath).ToLowerInvariant(), f.Size)).ToHashSet();

        foreach (var record in open)
        {
            var files = Read(record);
            var present = NamesOf(record).SelectMany(n => leaves[n]).Where(x => !record.InLibrary || InLibrary(x.Leaf)).ToList();
            if (present.Count == 0 && !all) continue;
            // The same movie or season came back in another file, such as a better one, so nothing was cleaned up.
            var replaced = titles[record.StableKey].Any(e => TitleRow.SeasonOf(e) == record.Season && AllocationVerifier.Leaves(e).Any(InLibrary)
                && !(e.AddedDate <= record.MarkedAt));
            if (present.Count > 0 ? present.All(x => x.Entry.RetentionPolicy != RetentionPolicyType.Delete) : replaced)
            {
                db.CleanupRecords.Remove(record);
                continue;
            }
            if (present.Count > 0)
            {
                record.GoneAt = null;
                continue;
            }
            record.GoneAt ??= DateTime.UtcNow;
            if (files.Any(f => identities.Contains((f.Id, f.Size)) || f.Names.Any(n => names.Contains((n.ToLowerInvariant(), f.Size))))) continue;
            // The files of a deleted title are read right away, so that can be after the last scan.
            record.FreedAt = scannedAt > record.GoneAt ? scannedAt : record.GoneAt;
            record.FreedBytes = files.Sum(f => f.Allocated);
        }
    }

    // Remembers the files of what is marked now. Files that went earlier stay in, since a season can go one episode at a time.
    private static void Remember(AppDbContext db, List<CleanupRecord> open, List<MatchedMediaEntry> marked, AllocationVerifier.ScanIndex index)
    {
        foreach (var entry in marked)
        {
            var key = TitleKeys.Of(entry).First();
            var season = TitleRow.SeasonOf(entry);
            var record = open.FirstOrDefault(r => r.StableKey == key && r.Season == season && r.FileName == entry.FileName);
            // A file can be in several titles, or left over by one that is gone already. It counts once.
            var taken = open.Where(r => r != record).SelectMany(Read).Select(f => f.Id).ToHashSet();
            var found = AllocationVerifier.Leaves(entry).Select(l => (l.FileName, File: AllocationVerifier.LocateFile(l, index)))
                .Where(x => x.File != null && !taken.Contains(x.File.Identity!)).GroupBy(x => x.File!.Identity!).Select(g =>
                {
                    var paths = index.Paths(g.Key);
                    var file = paths[0];
                    // With a path outside of the scanned folder, nobody can tell when the space is free.
                    return new TrackedFile(g.Key, file.Size, paths.Count == file.HardlinkCount ? file.Allocated : 0,
                        [.. paths.Select(p => NameOf(p.FilePath)).Concat(g.Select(x => x.FileName)).Distinct(StringComparer.OrdinalIgnoreCase)]);
                }).ToList();
            if (found.Count == 0) continue;

            if (record == null)
            {
                db.CleanupRecords.Add(record = new CleanupRecord
                {
                    StableKey = key, Season = season, FileName = entry.FileName, MarkedAt = DateTime.UtcNow,
                    Title = TitleKeys.IsShowKey(key)
                        ? (entry.SonarrSeries ?? entry.SonarrEpisode?.Series)?.Title ?? SeasonSuffix().Replace(entry.FileName, "") : entry.FullTitle
                });
                open.Add(record);
            }
            record.Reason ??= entry.DeletionReasons.Where(r => r.ScoreDelta > 0).MaxBy(r => r.ScoreDelta)?.Description;
            record.InLibrary |= AllocationVerifier.Leaves(entry).Any(InLibrary);
            var files = JsonSerializer.Serialize(Read(record).Where(old => !found.Any(old.IsSameAs)).Concat(found).ToList());
            if (record.Files != files) record.Files = files;
        }
    }

    /// <summary>What was marked and is gone, the latest first.</summary>
    public async Task<List<CleanedTitle>> GetAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var records = await db.CleanupRecords.AsNoTracking().Where(r => r.GoneAt != null).ToListAsync(ct);
        if (records.Count == 0) return [];
        var scannedAt = (await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct))?.FilesAsOf;
        var names = await MovieNames.LoadAsync(db, ct);
        return records
            .GroupBy(r => (Key: TitleKeys.IsShowKey(r.StableKey) ? r.StableKey : r.Id.ToString(),
                State: r.FreedAt != null ? CleanedState.Freed : r.GoneAt > scannedAt ? CleanedState.WaitingForScan : CleanedState.StillOnDisk, Day: r.FreedAt?.Date))
            .Select(g => new CleanedTitle(g.First().StableKey, TitleKeys.IsShowKey(g.First().StableKey) ? g.First().Title : names.Shorten(g.First().Title), g.Select(r => r.Season).OfType<int>().Distinct().Count(),
                g.Select(r => r.Reason).OfType<string>().FirstOrDefault(), g.Max(r => r.FreedAt ?? r.GoneAt)!.Value,
                g.Key.State == CleanedState.Freed ? g.Sum(r => r.FreedBytes) : g.SelectMany(Read).Sum(f => f.Allocated), g.Key.State))
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.Bytes).ToList();
    }

    private static List<TrackedFile> Read(CleanupRecord record) => JsonSerializer.Deserialize<List<TrackedFile>>(record.Files) ?? [];

    private static bool InLibrary(MatchedMediaEntry leaf) => leaf.PlexFile != null || leaf.PlexEpisodeFile != null
        || !string.IsNullOrEmpty(leaf.RadarrMovie?.FilePath) || !string.IsNullOrEmpty(leaf.SonarrEpisode?.FilePath);

    private static string NameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    [GeneratedRegex(@" - Season \d+$")]
    private static partial Regex SeasonSuffix();
}
