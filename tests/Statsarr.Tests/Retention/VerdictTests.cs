using Statsarr.Data;
using Xunit;
using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.Retention;

public class VerdictTests
{
    [Theory]
    [InlineData(DeletionRuleService.SeedingRule, VerdictKind.NotYet, "Not yet", "actively seeding")]
    [InlineData(DeletionRuleService.UnmonitorRule, VerdictKind.NotYet, "Not yet", "unmonitor the next season first")]
    [InlineData("Protected: Requested within 3 months", VerdictKind.NotYet, "Not yet", "requested within 3 months")]
    [InlineData("Protected: Watched within 60 days", VerdictKind.No, "No", "watched within 60 days")]
    [InlineData("Last completed 97 days ago (+6) [Score: 6]", VerdictKind.No, "No", "low score")]
    [InlineData("No files on disk (0 B)", VerdictKind.No, "Nothing to delete", "no files on disk")]
    [InlineData("", VerdictKind.No, "No", "nothing speaks for it")]
    public void SaysWhatHoldsItBack(string rule, VerdictKind kind, string answer, string why) =>
        Assert.Equal(new Verdict(kind, answer, why), Verdict.For(new MatchedMediaEntry { DeletionRule = rule }));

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
        var verdict = Verdict.For(new MatchedMediaEntry { DeletionRule = DeletionRuleService.SeedingRule, DeletionReasons = [new("X", "Watched within 2 months", score)] });
        Assert.Equal(new Verdict(VerdictKind.NotYet, "Not yet", "requested within 3 months"), Verdict.For(new MatchedMediaEntry
            { DeletionRule = DeletionRuleService.SeedingRule, DeletionReasons = [new("WANTED", "Requested within 3 months", 0)] }));
        Assert.Equal(why == null ? new Verdict(VerdictKind.NotYet, "Not yet", "actively seeding") : new Verdict(VerdictKind.No, "No", why), verdict);
    }

    // 60 GB frees enough for 15 more points once it stops seeding.
    [Theory]
    [InlineData(10, 60, VerdictKind.NotYet)]
    [InlineData(4, 60, VerdictKind.No)]
    [InlineData(10, 5, VerdictKind.No)]
    [InlineData(0, 60, VerdictKind.No)]
    public void ALargeTitleCanStillBeSuggestedAfterSeeding(int score, long gigabytes, VerdictKind kind) =>
        Assert.Equal(kind, Verdict.For(new MatchedMediaEntry { DeletionRule = DeletionRuleService.SeedingRule, DeletionReasons = [new("X", "Watched within 2 months", score)] }, gigabytes << 30).Kind);

    [Fact]
    public void OnlyWhatNeedsALookIsAWarning()
    {
        var orange = Enum.GetValues<VerdictKind>().Where(k => new Verdict(k, "").Color == MudBlazor.Color.Warning);
        Assert.Equal([VerdictKind.Check, VerdictKind.Probably], orange);
        Assert.Equal(VerdictKind.Check, Verdict.For(new MatchedMediaEntry { DeletionRule = "Paused: Plex is Stale", IsDeletionPausedDueToStaleSync = true }).Kind);
    }

    [Fact]
    public void AChoiceMadeByHandComesFirst()
    {
        Assert.Equal(new Verdict(VerdictKind.Marked, "Marked for deletion", "actively seeding"),
            Verdict.For(new MatchedMediaEntry { RetentionPolicy = RetentionPolicyType.Delete, DeletionRule = DeletionRuleService.SeedingRule }));
        Assert.Equal(new Verdict(VerdictKind.No, "Keep it", "keep forever"),
            Verdict.For(new MatchedMediaEntry { RetentionPolicy = RetentionPolicyType.KeepForever, DeletionRule = "Protected: Keep forever" }));
    }
}
