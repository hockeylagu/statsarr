using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>What the last scan found on the disk that someone can clean up.</summary>
/// <param name="Kept">Files no app knows that someone keeps.</param>
/// <param name="ReadOnly">The scanned folder can't be changed, so the files are only listed.</param>
public record DiskLists(List<MissingHardlink> Copies, List<UnknownFile> Unknown, List<UnknownFile> Recycled, List<UnknownFile> Kept, bool ReadOnly)
{
    public static readonly DiskLists Empty = new([], [], [], [], false);
    public int Count => Copies.Count + Unknown.Count + Recycled.Count;
}

/// <summary>The lists of the dashboard that <see cref="DashboardFilter"/> can't tell from one match, for the filter in Library.</summary>
public class LibraryLists(IDbContextFactory<AppDbContext> factory, MissingFiles missing, NextSeasons seasons, UnknownFiles unknown, IRetentionPolicyService policies)
{
    /// <summary>Lists of files, which are not titles.</summary>
    public const string Copies = "copies", Unknown = "unknown-files", Recycled = "recycle-bin";
    public const string Watched = "watched-next", Finished = "finished", Blocked = "blocked", Missing = "missing-files", Gone = "gone", DifferentIds = "different-ids";

    public static bool IsFiles(string? list) => list is Copies or Unknown or Recycled;
    public static bool IsTitles(string? list) => list is Watched or Finished or Blocked or Missing or Gone or DifferentIds;

    /// <param name="only">The one list that is needed, or all of them.</param>
    public async Task<DiskLists> LoadFilesAsync(string? only = null)
    {
        List<UnknownFile> all = only == Recycled ? [] : await unknown.LoadAsync();
        var files = all.Where(f => f.Kept == null).ToList();
        // A copy that no app knows can go, so there is nothing to link.
        var lists = new DiskLists(only is null or Copies ? await missing.LoadMissingHardlinksAsync(files.SelectMany(f => f.Paths).ToHashSet()) : [], files,
            only is null or Recycled ? await unknown.LoadRecycledAsync() : [], [.. all.Where(f => f.Kept != null)], false);
        return lists.Count == 0 ? lists : lists with { ReadOnly = await DiskChanges.IsReadOnlyAsync(factory) };
    }

    /// <summary>The keys of the titles that the dashboard has in this list.</summary>
    public async Task<HashSet<string>> LoadTitlesAsync(string list)
    {
        if (list == Missing) return [.. (await missing.LoadMissingAsync()).Where(m => m.Id > 0).Select(m => $"{(m.Episodes.Count == 0 ? "tmdb" : "tvdb")}:{m.Id}")];
        if (list == Gone) return [.. (await missing.LoadGoneAsync()).Select(g => g.Key).OfType<string>()];
        if (list == DifferentIds) return [.. (await DifferentId.LoadAsync(factory)).Select(d => d.Key)];

        var skipped = TitleKeys.SkippedShows(await policies.GetPoliciesAsync(), DateOnly.FromDateTime(DateTime.Now)).Keys.ToHashSet();
        List<SonarrSeriesRecord> shows;
        if (list == Finished) shows = await seasons.LoadFinishedShowsAsync();
        else
        {
            shows = [.. (await seasons.LoadNextSeasonsAsync()).Start.Select(i => i.Series).OfType<SonarrSeriesRecord>()];
            if (list == Blocked)
            {
                // One that people watch is better monitored again than opened for requests.
                var watched = shows.Select(s => s.Id).ToHashSet();
                shows = [.. (await seasons.LoadBlockedShowsAsync()).Where(s => !watched.Contains(s.Id))];
            }
        }
        return [.. shows.Where(s => !skipped.Contains(TitleKeys.SkipKey(s))).Select(TitleKeys.ShowKey)];
    }
}
