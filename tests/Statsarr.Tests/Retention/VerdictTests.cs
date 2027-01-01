using Statsarr.Components.Shared;
using Statsarr.Data;
using Xunit;
using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.Retention;

public class VerdictTests
{
    [Theory]
    [InlineData(HoldReason.Seeding, "Actively seeding", VerdictKind.NotYet, "Not yet", "actively seeding")]
    [InlineData(HoldReason.UnmonitorFirst, "Unmonitor the next season first", VerdictKind.NotYet, "Not yet", "unmonitor the next season first")]
    [InlineData(HoldReason.Requested, "Requested within 3 months", VerdictKind.NotYet, "Not yet", "requested within 3 months")]
    [InlineData(HoldReason.Watched, "Watched within 60 days", VerdictKind.No, "No", "watched within 60 days")]
    [InlineData(HoldReason.None, "Last completed 97 days ago (+6) [Score: 6]", VerdictKind.No, "No", "low score")]
    [InlineData(HoldReason.NoFiles, "No files on disk (0 B)", VerdictKind.NoFiles, "Nothing to delete", "no files on disk")]
    [InlineData(HoldReason.None, "", VerdictKind.No, "No", "nothing speaks for it")]
    public void SaysWhatHoldsItBack(HoldReason hold, string rule, VerdictKind kind, string answer, string why)
    {
        var verdict = Verdict.For(new MatchedMediaEntry { Hold = hold, DeletionRule = rule, DeletionReasons = rule.Contains("Score") ? [new("WATCHED", "Last completed 97 days ago", 6)] : [] });
        Assert.Equal((new Verdict(kind, why), answer), (verdict, verdict.Answer));
    }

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
        var verdict = Verdict.For(new MatchedMediaEntry { Hold = HoldReason.Seeding, DeletionRule = "Actively seeding", DeletionReasons = [new("X", "Watched within 2 months", score)] });
        Assert.Equal(new Verdict(VerdictKind.NotYet, "requested within 3 months"), Verdict.For(new MatchedMediaEntry
            { Hold = HoldReason.Seeding, DeletionRule = "Actively seeding", DeletionReasons = [new("WANTED", "Requested within 3 months", 0, HoldReason.Requested)] }));
        Assert.Equal(why == null ? new Verdict(VerdictKind.NotYet, "actively seeding") : new Verdict(VerdictKind.No, why), verdict);
    }

    // 60 GB frees enough for 15 more points once it stops seeding.
    [Theory]
    [InlineData(10, 60, VerdictKind.NotYet)]
    [InlineData(4, 60, VerdictKind.No)]
    [InlineData(10, 5, VerdictKind.No)]
    [InlineData(0, 60, VerdictKind.No)]
    public void ALargeTitleCanStillBeSuggestedAfterSeeding(int score, long gigabytes, VerdictKind kind) =>
        Assert.Equal(kind, Verdict.For(new MatchedMediaEntry { Hold = HoldReason.Seeding, DeletionRule = "Actively seeding", DeletionReasons = [new("X", "Watched within 2 months", score)] }, gigabytes << 30).Kind);

    [Theory]
    [InlineData(HoldReason.Seeding, "Actively seeding", "Don't delete yet", "Protected: Actively seeding")]
    [InlineData(HoldReason.Watched, "Watched within 60 days", "Don't delete", "Protected: Watched within 60 days")]
    [InlineData(HoldReason.Paused, "Plex did not sync", "Can't tell yet", "Paused: Plex did not sync")]
    [InlineData(HoldReason.Uncertain, "Uncertain identity or retention date", "Check it first", "Review required: uncertain identity or retention date")]
    [InlineData(HoldReason.NoFiles, "No files on disk", "Nothing to delete", "No files on disk")]
    [InlineData(HoldReason.RestOfShow, "Waiting for the rest of the show: Actively seeding", "Don't delete yet", "Waiting for the rest of the show: Actively seeding")]
    public void SaysTheSameNextToOtherQuestions(HoldReason hold, string sentence, string aboutDeleting, string heldBy)
    {
        Assert.Equal(aboutDeleting, Verdict.For(new MatchedMediaEntry { Hold = hold, DeletionRule = sentence, IsDeletionPausedDueToStaleSync = hold == HoldReason.Paused }).AboutDeleting);
        Assert.Equal(heldBy, Verdict.HeldBy(hold, sentence));
    }

    [Fact]
    public void OnlyWhatNeedsALookIsAWarning()
    {
        var orange = Enum.GetValues<VerdictKind>().Where(k => VerdictColors.Of(k) == MudBlazor.Color.Warning);
        Assert.Equal([VerdictKind.Unknown, VerdictKind.Check, VerdictKind.Probably], orange);
        Assert.Equal(VerdictKind.Unknown, Verdict.For(new MatchedMediaEntry { Hold = HoldReason.Paused, DeletionRule = "Plex is Stale", IsDeletionPausedDueToStaleSync = true }).Kind);
    }

    [Fact]
    public void AChoiceMadeByHandComesFirst()
    {
        Assert.Equal(new Verdict(VerdictKind.Marked, "actively seeding"),
            Verdict.For(new MatchedMediaEntry { RetentionPolicy = RetentionPolicyType.Delete, Hold = HoldReason.Seeding, DeletionRule = "Actively seeding" }));
        Assert.Equal(new Verdict(VerdictKind.Kept, "keep forever"),
            Verdict.For(new MatchedMediaEntry { RetentionPolicy = RetentionPolicyType.KeepForever, Hold = HoldReason.Kept, DeletionRule = "Keep forever" }));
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

    [Fact]
    public void MainReason_IsTheStrongestWithoutThePoints()
    {
        var entry = new MatchedMediaEntry { DeletionReasons = [new("OLD", "Added 3 years ago", 10), new("NEVER", "Never watched", 60), new("SIZE", "Frees 5 GiB", 80)] };
        Assert.Equal("Never watched", Verdict.MainReason(entry));
    }
}
