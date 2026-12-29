using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests;

public class CleanupTotalsTests
{
    private static MatchedMediaEntry Season(int show, int season, int score, bool marked = false) => new()
    {
        FileName = $"Show {show} - Season {season}", IsSeasonGroup = true, SeasonNumber = season, SonarrSeries = new() { Title = $"Show {show}", TvdbId = show },
        PlexEpisodeFile = new() { Size = 100 }, VerifiedBytes = 100, DeletionScore = score,
        DeletionLevel = score >= 80 ? DeletionPriority.Critical : score >= 60 ? DeletionPriority.Important : score > 0 ? DeletionPriority.Normal : DeletionPriority.None,
        RetentionPolicy = marked ? RetentionPolicyType.Delete : RetentionPolicyType.Standard
    };

    [Fact]
    public void AShowCountsOnceAndAMarkedSeasonApart()
    {
        var titles = TitleRow.Group([Season(1, 1, 70), Season(1, 2, 70), Season(1, 3, 70, marked: true), Season(2, 1, 40), Season(3, 1, 0)]);

        Assert.Equal(new CleanupTotals("recommended", 1, 200), CleanupTotals.For("recommended", titles));
        Assert.Equal(new CleanupTotals("marked", 1, 100), CleanupTotals.For("marked", titles));
    }

    [Theory]
    [InlineData(70, RetentionPolicyType.Standard, true, true)]
    [InlineData(70, RetentionPolicyType.Delete, true, false)]
    [InlineData(0, RetentionPolicyType.Delete, true, false)]
    [InlineData(0, RetentionPolicyType.Standard, false, false)]  // Seeding, or nothing speaks for it.
    [InlineData(0, RetentionPolicyType.KeepForever, false, false)]
    public void OnlySuggestedAndMarkedTitlesCanBeSelected(int score, RetentionPolicyType policy, bool select, bool decide)
    {
        var entry = Season(1, 1, score);
        entry.RetentionPolicy = policy;
        Assert.Equal((select, decide), (CleanupTotals.CanSelect(entry), CleanupTotals.CanDecide(entry)));
    }

    [Fact]
    public void AShowIsMarkedAsAWholeAndASeasonFromItsDetailsAlone()
    {
        var titles = TitleRow.Group([Season(1, 1, 70), Season(1, 2, 70)]);
        var (title, parts) = Assert.Single(titles);

        var whole = Assert.Single(Decisions.MarkRows(title, parts));
        Assert.Equal(("Show 1", "tvdb:1", true), (whole.FileName, whole.StableKey, whole.IsWholeShow));
        var season = Assert.Single(Decisions.MarkRows(parts[1], [parts[1]], onlyThis: true));
        Assert.Equal(("Show 1 - Season 2", false, 2), (season.FileName, season.IsWholeShow, season.SeasonNumber));
    }

    [Theory]
    [InlineData(85, RetentionPolicyType.Standard, "Yes · 85")]
    [InlineData(70, RetentionPolicyType.Standard, "Probably · 70")]
    [InlineData(45, RetentionPolicyType.Standard, "Maybe · 45")]
    [InlineData(85, RetentionPolicyType.Delete, "Marked")]
    [InlineData(0, RetentionPolicyType.KeepForever, "Kept")]
    [InlineData(0, RetentionPolicyType.Standard, null)]
    public void TheListSaysTheAnswerOrWhatWasDecided(int score, RetentionPolicyType policy, string? answer)
    {
        var entry = Season(1, 1, score);
        entry.RetentionPolicy = policy;
        Assert.Equal(answer, Verdict.InList(entry));
    }

    [Fact]
    public void TheListSaysNotYetForWhatWaitsForAnotherStep()
    {
        var entry = Season(1, 1, 0);
        (entry.DeletionRule, entry.DeletionReasons) = (DeletionRuleService.UnmonitorRule, [new("X", "Never watched", 70)]);
        Assert.Equal("Not yet · 70", Verdict.InList(entry));
    }
}
