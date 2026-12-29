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
    public void Files_ShareTheirFolder()
    {
        MatchedMediaEntry File(string path) => new() { FileName = path, PlexEpisodeFile = new PlexEpisodeFileRecord { FilePath = path } };

        var one = MediaFiles.Of(File("/tv/Show/Season 01/S01E01.1080p.mkv"));
        Assert.Equal((1, "/tv/Show/Season 01/S01E01.1080p.mkv", "1080p"), (one!.Count, one.Path, one.Quality));

        var season = new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [File("/tv/Show/Season 01/S01E01.mkv"), File("/tv/Show/Season 01/S01E02.mkv")] };
        Assert.Equal((2, "/tv/Show/Season 01"), (MediaFiles.Of(season)!.Count, MediaFiles.Of(season)!.Path));
        Assert.Null(MediaFiles.Of(new MatchedMediaEntry { FileName = "gone" }));
    }

    [Fact]
    public void MainReason_IsTheStrongestWithoutThePoints()
    {
        var entry = new MatchedMediaEntry { DeletionReasons = [new("OLD", "Added 3 years ago", 10), new("NEVER", "Never watched", 60), new("SIZE", "Frees 5 GiB", 80)] };
        Assert.Equal("Never watched", Verdict.MainReason(entry));
    }
}
