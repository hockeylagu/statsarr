using Statsarr.Data;
using Xunit;
using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.Retention;

public class VerdictTests
{
    [Theory]
    [InlineData(DeletionRuleService.SeedingRule, VerdictKind.NotYet, "Not yet", "actively seeding")]
    [InlineData(DeletionRuleService.UnmonitorRule, VerdictKind.NotYet, "Not yet", "unmonitor the next season in Sonarr first")]
    [InlineData("Protected: Watched within 60 days", VerdictKind.No, "No", "watched within 60 days")]
    [InlineData("Last completed 97 days ago (+6) [Score: 6]", VerdictKind.No, "No", "low score")]
    [InlineData("No files on disk (0 B)", VerdictKind.No, "Nothing to delete", "no files on disk")]
    [InlineData("", VerdictKind.No, "No", "nothing speaks for it")]
    public void SaysWhatHoldsItBack(string rule, VerdictKind kind, string answer, string why) =>
        Assert.Equal(new Verdict(kind, answer, why), Verdict.For(new() { DeletionRule = rule }));

    [Fact]
    public void FollowsTheScoreOfTheDashboard()
    {
        Assert.Equal(VerdictKind.Yes, Verdict.For(new() { DeletionScore = 80, DeletionLevel = DeletionPriority.Critical }).Kind);
        Assert.Equal(VerdictKind.Probably, Verdict.For(new() { DeletionScore = 60, DeletionLevel = DeletionPriority.Important }).Kind);
        Assert.Equal(VerdictKind.Maybe, Verdict.For(new() { DeletionScore = 59, DeletionLevel = DeletionPriority.Normal }).Kind);
    }

    [Fact]
    public void AChoiceMadeByHandComesFirst()
    {
        Assert.Equal(new Verdict(VerdictKind.Marked, "Marked for deletion", "actively seeding"),
            Verdict.For(new() { RetentionPolicy = RetentionPolicyType.Delete, DeletionRule = DeletionRuleService.SeedingRule }));
        Assert.Equal(new Verdict(VerdictKind.No, "Keep it", "keep forever"),
            Verdict.For(new() { RetentionPolicy = RetentionPolicyType.KeepForever, DeletionRule = "Protected: Keep forever" }));
    }
}
