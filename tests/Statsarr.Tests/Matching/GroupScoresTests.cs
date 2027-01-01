using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

/// <summary>What a choice changes, and only that.</summary>
public sealed class GroupScoresTests : GroupScoresTestBase
{
    private async Task<Dictionary<string, long>> CalculatedAsync()
    {
        using var db = _library.Factory.CreateDbContext();
        return await db.Titles.Select(t => new { t.FileName, t.Score!.Choices }).ToDictionaryAsync(t => t.FileName, t => t.Choices);
    }

    [Fact]
    public async Task AKeptTitleProtectsTheOtherTitleOfItsTorrent()
    {
        var rows = await _library.Matching.GetMatchSummaryAsync();
        TitleSummary Row(IEnumerable<TitleSummary> all, string file) => all.Single(r => r.FileName == file);
        Assert.True(Row(rows, "Right.2004.mkv").DeletionScore > 0);

        await _library.Policies.KeepAsync([Row(rows, "Left.2003.mkv")], null);
        Assert.Equal("Shares torrent pack with a protected title", Row(await _library.Matching.GetMatchSummaryAsync(), "Right.2004.mkv").DeletionRule);

        await _library.Policies.UnkeepAsync([Row(rows, "Left.2003.mkv")]);
        Assert.True(Row(await _library.Matching.GetMatchSummaryAsync(), "Right.2004.mkv").DeletionScore > 0);
    }

    [Fact]
    public async Task AChoiceOnlyCalculatesTheTitlesItCanChange()
    {
        var left = await RowAsync("Left.2003.mkv");
        Assert.All((await CalculatedAsync()).Values, c => Assert.Equal(0, c));

        await _library.Policies.KeepAsync([left], null);
        Assert.True(await _library.Matching.UpdateMatchesAsync());
        Assert.False(await _library.Matching.UpdateMatchesAsync());
        Assert.Equal(["Left.2003.mkv", "Right.2004.mkv"], (await CalculatedAsync()).Where(c => c.Value > 0).Select(c => c.Key).Order());

        // A show has its seasons, and what is listed of it without a file.
        await _library.Policies.SkipNextSeasonsAsync(new SonarrSeriesRecord { TvdbId = 12, Title = "Running" }, null);
        await _library.Matching.UpdateMatchesAsync();
        Assert.All((await CalculatedAsync()).Where(c => c.Value == 2), c => Assert.StartsWith("Running", c.Key));
        Assert.Equal(2, (await CalculatedAsync()).Values.Max());
    }

    [Fact]
    public async Task DeletingOnlyLoadsTheTitleAndWhatSharesItsTorrent()
    {
        await _library.Policies.MarkForDeletionAsync([await RowAsync("Left.2003.mkv")]);

        var group = await _library.Matching.GetGroupsAsync(["TMDB:3"]);

        Assert.Equal([("Left.2003.mkv", RetentionPolicyType.Delete), ("Right.2004.mkv", RetentionPolicyType.Standard)], group.Select(e => (e.FileName, e.RetentionPolicy)));
        Assert.All(group, e => Assert.Equal("Pack", e.Torrent?.Name));
        Assert.Empty(await _library.Matching.GetGroupsAsync(["tmdb:404"]));
        // A sync can change what belongs together, so that is found out first.
        await _library.Store.MarkStaleAsync();
        Assert.Equal(2, (await _library.Matching.GetGroupsAsync(["tmdb:3"])).Count);
        Assert.False((await _library.Store.GetStateAsync()).AreLinksStale);
    }

    [Fact]
    public async Task AChoiceMadeDuringACalculationIsNotForgotten()
    {
        var left = await RowAsync("Left.2003.mkv");
        // As when it is made while everything is calculated, and the app stops right after.
        var (before, entries) = (await _library.Store.GetStateAsync(), await _library.Matching.GetMatchedMediaAsync());
        await _library.Policies.KeepAsync([left], null);
        await _library.Store.SaveAsync(entries, before);
        _library.Restart();
        Assert.Equal("Keep forever", (await RowAsync("Left.2003.mkv")).DeletionRule);
        await CheckAsync();

        // The same for one that is made while the scores of its group are calculated.
        (before, entries) = (await _library.Store.GetStateAsync(), await _library.Matching.GetGroupsAsync(["tmdb:3"]));
        await _library.Policies.UnkeepAsync([left]);
        await _library.Store.SaveScoresAsync(entries, before, all: false);
        _library.Restart();
        Assert.True((await RowAsync("Left.2003.mkv")).DeletionScore > 0);
        await CheckAsync();
    }

    [Fact]
    public async Task AChoiceThatCannotBeSavedChangesNothing()
    {
        await _library.Matching.UpdateMatchesAsync();
        using var db = _library.Factory.CreateDbContext();
        db.RetentionPolicies.AddRange(new RetentionPolicyRecord { StableKey = "tmdb:1", MediaType = "movie", Title = "Alone" }, new RetentionPolicyRecord { StableKey = "tmdb:1", MediaType = "movie", Title = "Alone" });

        await Assert.ThrowsAsync<DbUpdateException>(() => _library.Store.SaveChoiceAsync(db, ["tmdb:1"]));

        Assert.Equal(0, (await _library.Store.GetStateAsync()).Choices);
        Assert.False(await _library.Matching.UpdateMatchesAsync());
    }

    [Fact]
    public async Task CleanupsAreTheSameWhenOnlyTheGroupIsCalculated()
    {
        async Task<List<string>> CleanupsAsync()
        {
            using var db = _library.Factory.CreateDbContext();
            return [.. (await db.CleanupRecords.ToListAsync()).Select(r => $"{r.StableKey}|{r.Season}|{r.FileName}|{r.Title}|{r.Reason}|{r.Files}|{r.GoneAt != null}|{r.FreedAt != null}").Order(StringComparer.Ordinal)];
        }
        async Task CheckCleanupsAsync(int count)
        {
            await _library.Matching.UpdateMatchesAsync();
            var now = await CleanupsAsync();
            Assert.Equal(count, now.Count);
            await _library.Store.MarkStaleAsync();
            await _library.Matching.UpdateMatchesAsync();
            Assert.Equal(await CleanupsAsync(), now);
        }
        // Another movie is the same file on the disk under another name, without a torrent in common.
        using (var db = _library.Factory.CreateDbContext())
        {
            var file = db.FileRecords.Single(f => f.FilePath.EndsWith("Twice.2002.2160p.mkv"));
            file.HardlinkCount = 2;
            db.FileRecords.Add(new() { FilePath = "/data/movies/Again/Again.2001.mkv", Size = file.Size, Allocated = file.Allocated, Identity = file.Identity, HardlinkCount = 2 });
            db.PlexMovieRecords.Add(new() { PlexKey = "m9", Title = "Again", Year = 2001, TmdbId = 99, LibraryKey = "1", AddedAt = DateTime.UtcNow.AddYears(-2), MediaFiles = [new() { FilePath = "/data/movies/Again/Again.2001.mkv", Size = file.Size }] });
            db.SaveChanges();
        }
        await _library.Store.MarkStaleAsync();
        var rows = await _library.Matching.GetMatchSummaryAsync();
        var (one, again) = (rows.Single(r => r.StableKey == "tmdb:2" && r.FileName.Contains("2160p")), rows.Single(r => r.StableKey == "tmdb:99"));
        one.IsVersion = true;
        var ended = rows.Where(r => r.StableKey == "tvdb:11").ToList();
        Assert.Equal(3, ended.Count);

        await _library.Policies.MarkForDeletionAsync([one]);
        await CheckCleanupsAsync(1);
        // The file counts once.
        await _library.Policies.MarkForDeletionAsync([again]);
        await CheckCleanupsAsync(1);
        // Still marked by the other one.
        await _library.Policies.UnmarkAsync([one]);
        await CheckCleanupsAsync(1);
        foreach (var season in ended) await _library.Policies.MarkForDeletionAsync([season]);
        await CheckCleanupsAsync(4);
        await _library.Policies.UnmarkAsync([again]);
        await CheckCleanupsAsync(3);
        await _library.Policies.UnmarkAsync(ended);
        await CheckCleanupsAsync(0);
    }

    [Fact]
    public async Task ARowOfTheLibraryOpensWithItsFiles()
    {
        var list = await _library.Matching.GetLibraryAsync();
        foreach (var row in TitleRow.Group(list))
        {
            var files = await _library.Matching.GetGroupsAsync([row.Entry.StableKey]);
            var open = OpenTitle.Find(files, row.Entry.StableKey, [.. row.Parts.Select(p => p.FileName)], joined: true)!;
            Assert.Equal(TitleRow.NameOf(row.Entry), TitleRow.NameOf(open.Entry));
            Assert.Equal(row.Parts.Select(p => p.FileName), open.Rows.Select(p => p.FileName));
            var one = OpenTitle.Find(files, row.Entry.StableKey, [row.Parts[^1].FileName], joined: false)!;
            Assert.Equal((row.Parts[^1].FileName, 1), (one.Entry.FileName, one.Rows.Count));
            // All of the show or movie, also for one part of it.
            Assert.Equal(open.Show.Select(p => p.FileName), one.Show.Select(p => p.FileName));
        }

        // A choice can split a row while it is open.
        var show = TitleRow.Group(list).First(r => r.Parts.Count > 1 && TitleKeys.IsShowKey(r.Entry.StableKey));
        await _library.Policies.MarkForDeletionAsync((await _library.Matching.GetGroupsAsync([show.Entry.StableKey])).First(t => t.FileName == show.Parts[0].FileName));
        var rest = OpenTitle.Find(await _library.Matching.GetGroupsAsync([show.Entry.StableKey]), show.Entry.StableKey, [.. show.Parts.Skip(1).Select(p => p.FileName)], joined: true)!;
        Assert.Equal(show.Parts.Skip(1).Select(p => p.FileName), rest.Rows.Select(p => p.FileName));
        // The details of the whole show still have all of its seasons.
        var seasons = await _library.Matching.GetGroupsAsync([show.Entry.StableKey]);
        var whole = OpenTitle.WholeShow(seasons, show.Entry.StableKey)!;
        Assert.Equal((show.Entry.FileName, show.Entry.TotalSize, show.Entry.StableKey), (whole.FileName, whole.TotalSize, whole.StableKey));
        Assert.Equal(seasons.SelectMany(f => f.MatchReasons).Select(r => (r.Link, r.Method)).ToHashSet(), whole.MatchReasons.Select(r => (r.Link, r.Method)).ToHashSet());
        Assert.Null(OpenTitle.WholeShow([], show.Entry.StableKey));
        Assert.Null(OpenTitle.Find([], "tmdb:404", ["gone.mkv"], joined: true));
    }

    [Fact]
    public async Task ARowOpensWithTheScoresOfTheListItIsIn()
    {
        var row = (await _library.Matching.GetLibraryAsync()).Single(t => t.StableKey == "tmdb:1" && t.PlexMovie != null);
        _library.SetHealth(SourceHealthState.Failed);
        Assert.Equal(row.DeletionRule, (await _library.Matching.LoadTitlesAsync(["tmdb:1"])).Single(t => t.FileName == row.FileName).DeletionRule);
        Assert.True((await _library.Matching.GetGroupsAsync(["tmdb:1"])).Single(t => t.FileName == row.FileName).IsDeletionPausedDueToStaleSync);
    }

    [Fact]
    public async Task WhereToDeleteFollowsAChoiceMadeWhileTheDialogIsOpen()
    {
        // Two movies share a torrent. Keeping one also keeps the torrent.
        var links = new AppLinkService(_library.Factory, new(_library.Factory), new());
        async Task<List<DeletePlace>> FindAsync() => await links.WhereToDeleteAsync("tmdb:3", new HashSet<string> { "Left.2003.mkv" }, false, await _library.Matching.GetGroupsAsync(["tmdb:3"]));
        var titles = await _library.Matching.GetGroupsAsync(["tmdb:3"]);
        foreach (var title in titles) await _library.Policies.MarkForDeletionAsync(title);
        var seen = await FindAsync();
        Assert.True(seen.Single(p => p.App == "qBittorrent").IsSuggested);
        Assert.True(TitleDeletion.IsCurrent(seen, await FindAsync(), false));
        await _library.Policies.SetPolicyAsync(titles.Single(t => t.StableKey == "tmdb:4"), RetentionPolicyType.KeepForever);
        var now = await FindAsync();
        Assert.False(now.Single(p => p.App == "qBittorrent").IsSuggested);
        Assert.False(TitleDeletion.IsCurrent(seen, now, false));
        // Without the torrent it can still go.
        Assert.True(TitleDeletion.IsCurrent(seen.Where(p => p.App == "Radarr"), now, false));

        await _library.Policies.SetPolicyAsync(titles.Single(t => t.StableKey == "tmdb:3"), RetentionPolicyType.KeepForever);
        Assert.Empty(await FindAsync());
    }
}
