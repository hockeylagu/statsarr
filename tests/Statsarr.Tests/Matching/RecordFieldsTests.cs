using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Matching;

public class RecordFieldsTests
{
    [Fact]
    public void Of_SaysTheStateInWordsAndHidesInternalIds()
    {
        var fields = RecordFields.Of(new SeerRequestRecord { Id = 7, ExternalId = 8, Status = 2, TmdbId = 603, RequestedByUsername = "alice" }).ToDictionary(f => f.Label, f => f.Value);

        Assert.Equal("Approved", fields["Status"]);
        Assert.Equal("603", fields["TMDB ID"]);
        Assert.Equal("alice", fields["Requested by username"]);
        Assert.DoesNotContain("Id", fields.Keys);
        Assert.DoesNotContain("External id", fields.Keys);
        Assert.DoesNotContain("Is finished", RecordFields.Of(new TorrentRecord()).Select(f => f.Label));
    }

    [Fact]
    public void Of_FormatsSizeAndDuration()
    {
        var fields = RecordFields.Of(new PlexMovieFileRecord { FilePath = "/m/a.mkv", Size = 1024 * 1024, Duration = 6_000_000 }).ToDictionary(f => f.Label, f => f.Value);

        Assert.Equal(FormattingHelper.FormatSize(1024 * 1024), fields["Size"]);
        Assert.Equal("100 min", fields["Duration"]);
    }

    [Fact]
    public void Of_SaysWhenATorrentWasAdded()
    {
        var added = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var fields = RecordFields.Of(new TorrentRecord { AddedOn = new DateTimeOffset(added).ToUnixTimeSeconds(), CompletionOn = -1 }).ToDictionary(f => f.Label, f => f.Value);

        Assert.Equal((FormattingHelper.FormatDate(added), "—"), (fields["Added on"], fields["Completion on"]));
    }

    [Theory]
    [InlineData("Episode 5", 5)]
    [InlineData("Episodes 1, 3", 3, 1)]
    [InlineData("Episodes 1–3, 5", 1, 2, 3, 5, 5)]
    public void Episodes_JoinsNumbersInARow(string text, params int[] numbers) => Assert.Equal(text, FormattingHelper.Episodes(numbers));

    [Fact]
    public void Files_HaveACountAndAQuality()
    {
        MatchedMediaEntry File(string path) => new() { FileName = path, PlexEpisodeFile = new PlexEpisodeFileRecord { FilePath = path } };

        Assert.Equal(new(1, "1080p"), MediaFiles.Of(File("/tv/Show/Season 01/S01E01.1080p.mkv")));
        Assert.Equal(2, MediaFiles.Of(new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [File("/tv/1.mkv"), File("/tv/2.mkv")] })!.Count);
        Assert.Null(MediaFiles.Of(new MatchedMediaEntry { FileName = "gone" }));
    }

    [Fact]
    public void MainReason_IsTheStrongestWithoutThePoints()
    {
        var entry = new MatchedMediaEntry { DeletionReasons = [new("OLD", "Added 3 years ago", 10), new("NEVER", "Never watched", 60), new("SIZE", "Frees 5 GiB", 80)] };
        Assert.Equal("Never watched", Verdict.MainReason(entry));
    }
}
