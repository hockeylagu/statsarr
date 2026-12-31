using Statsarr.Components.Shared;
using Statsarr.Data;
using Xunit;
using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.Retention;

public class VerdictTests
{
    [Theory]
    [InlineData(HoldReason.Seeding, "Protected: Actively seeding", VerdictKind.NotYet, "Not yet", "actively seeding")]
    [InlineData(HoldReason.UnmonitorFirst, "Not watched: unmonitor the next season first", VerdictKind.NotYet, "Not yet", "unmonitor the next season first")]
    [InlineData(HoldReason.Requested, "Protected: Requested within 3 months", VerdictKind.NotYet, "Not yet", "requested within 3 months")]
    [InlineData(HoldReason.Watched, "Protected: Watched within 60 days", VerdictKind.No, "No", "watched within 60 days")]
    [InlineData(HoldReason.None, "Last completed 97 days ago (+6) [Score: 6]", VerdictKind.No, "No", "low score")]
    [InlineData(HoldReason.NoFiles, "No files on disk (0 B)", VerdictKind.No, "Nothing to delete", "no files on disk")]
    [InlineData(HoldReason.None, "", VerdictKind.No, "No", "nothing speaks for it")]
    public void SaysWhatHoldsItBack(HoldReason hold, string rule, VerdictKind kind, string answer, string why) =>
        Assert.Equal(new Verdict(kind, answer, why), Verdict.For(new MatchedMediaEntry { Hold = hold, DeletionRule = rule, DeletionReasons = rule.Contains("Score") ? [new("WATCHED", "Last completed 97 days ago", 6)] : [] }));

    [Fact]
    public void FollowsTheScoreOfTheDashboard()
    {
        Assert.Equal(VerdictKind.Yes, Verdict.For(new MatchedMediaEntry { DeletionScore = 80, DeletionLevel = DeletionPriority.Critical }).Kind);
        Assert.Equal(VerdictKind.Probably, Verdict.For(new MatchedMediaEntry { DeletionScore = 60, DeletionLevel = DeletionPriority.Important }).Kind);
        Assert.Equal(VerdictKind.Maybe, Verdict.For(new MatchedMediaEntry { DeletionScore = 59, DeletionLevel = DeletionPriority.Normal }).Kind);
    }

    [Theory]
    [InlineData(0, "watched within 2 months")]
    [InlineData(19, "low score")]
    [InlineData(20, null)]
    public void SeedingOnlyHoldsBackWhatWouldBeSuggested(int score, string? why)
    {
        var verdict = Verdict.For(new MatchedMediaEntry { Hold = HoldReason.Seeding, DeletionRule = "Protected: Actively seeding", DeletionReasons = [new("X", "Watched within 2 months", score)] });
        Assert.Equal(new Verdict(VerdictKind.NotYet, "Not yet", "requested within 3 months"), Verdict.For(new MatchedMediaEntry
            { Hold = HoldReason.Seeding, DeletionRule = "Protected: Actively seeding", DeletionReasons = [new("WANTED", "Requested within 3 months", 0, HoldReason.Requested)] }));
        Assert.Equal(why == null ? new Verdict(VerdictKind.NotYet, "Not yet", "actively seeding") : new Verdict(VerdictKind.No, "No", why), verdict);
    }

    // 60 GB frees enough for 15 more points once it stops seeding.
    [Theory]
    [InlineData(10, 60, VerdictKind.NotYet)]
    [InlineData(4, 60, VerdictKind.No)]
    [InlineData(10, 5, VerdictKind.No)]
    [InlineData(0, 60, VerdictKind.No)]
    public void ALargeTitleCanStillBeSuggestedAfterSeeding(int score, long gigabytes, VerdictKind kind) =>
        Assert.Equal(kind, Verdict.For(new MatchedMediaEntry { Hold = HoldReason.Seeding, DeletionRule = "Protected: Actively seeding", DeletionReasons = [new("X", "Watched within 2 months", score)] }, gigabytes << 30).Kind);

    [Fact]
    public void OnlyWhatNeedsALookIsAWarning()
    {
        var orange = Enum.GetValues<VerdictKind>().Where(k => VerdictColors.Of(k) == MudBlazor.Color.Warning);
        Assert.Equal([VerdictKind.Check, VerdictKind.Probably], orange);
        Assert.Equal(VerdictKind.Check, Verdict.For(new MatchedMediaEntry { Hold = HoldReason.Paused, DeletionRule = "Paused: Plex is Stale", IsDeletionPausedDueToStaleSync = true }).Kind);
    }

    [Fact]
    public void AChoiceMadeByHandComesFirst()
    {
        Assert.Equal(new Verdict(VerdictKind.Marked, "Marked for deletion", "actively seeding"),
            Verdict.For(new MatchedMediaEntry { RetentionPolicy = RetentionPolicyType.Delete, Hold = HoldReason.Seeding, DeletionRule = "Protected: Actively seeding" }));
        Assert.Equal(new Verdict(VerdictKind.No, "Keep it", "keep forever"),
            Verdict.For(new MatchedMediaEntry { RetentionPolicy = RetentionPolicyType.KeepForever, Hold = HoldReason.Kept, DeletionRule = "Protected: Keep forever" }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Seeding [Score: 90]")]
    [InlineData("No files on disk")]
    [InlineData("Waiting for the rest of the show: Added within a day")]
    public void ASentenceDecidesNothing(string sentence)
    {
        foreach (var hold in Enum.GetValues<HoldReason>())
            foreach (var level in hold == HoldReason.None ? Enum.GetValues<DeletionPriority>() : [DeletionPriority.None])
                foreach (var score in new[] { 0, 10, 70 })
                {
                    MatchedMediaEntry Entry(string text) => new() { Hold = hold, DeletionLevel = level, DeletionRule = text, DeletionReasons = [new("X", text, score, hold)] };
                    var (one, other) = (Entry(sentence), Entry("Something else"));
                    Assert.Equal((Verdict.For(other).Kind, Verdict.For(other).Answer, other.IsScoredOnly, other.ShownScore, Verdict.InList(other)),
                        (Verdict.For(one).Kind, Verdict.For(one).Answer, one.IsScoredOnly, one.ShownScore, Verdict.InList(one)));
                    Assert.Equal(DashboardFilter.Includes(other, "seeding"), DashboardFilter.Includes(one, "seeding"));
                    Assert.Same(other, TitleRow.Decides([other, one]));
                    Assert.Same(one, TitleRow.Decides([one, other]));
                }
    }
}
