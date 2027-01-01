using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Retention;

/// <summary>The rules get everything, also the time, so an example needs no database.</summary>
public class DeletionDecisionsTests
{
    private static readonly DateTime Added = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static MatchedMediaEntry Decide(DateTime now, RetentionPolicyRecord? choice = null, TautulliHistoryRecord? play = null)
    {
        var movie = new MatchedMediaEntry
        {
            FileName = "Up.mkv", Status = MatchStatus.PlexOnly, PlexMovie = new() { PlexKey = "1", Title = "Up", TmdbId = 5, AddedAt = Added },
            PlexFile = new() { FilePath = "/movies/Up.mkv", Size = 100 }, TautulliHistory = play == null ? [] : [play]
        };
        var facts = new RuleFacts(now, DateOnly.FromDateTime(now), Added.AddYears(-1), [], false, choice == null ? [] : [choice], new Dictionary<string, string>());
        new DeletionDecisions(new(), facts).DecideAll([movie]);
        return movie;
    }

    [Fact]
    public void TheGivenTimeDecides()
    {
        Assert.Equal((HoldReason.Added, 0), (Decide(Added.AddDays(1)).Hold, Decide(Added.AddDays(1)).DeletionScore));
        var old = Decide(Added.AddYears(4));
        Assert.Equal((HoldReason.None, 60, DeletionPriority.Important), (old.Hold, old.DeletionScore, old.DeletionLevel));
        Assert.Equal("AGE_UNWATCHED", Assert.Single(old.DeletionReasons).Code);
    }

    [Theory]
    [InlineData(100, 100, 0)]
    [InlineData(180, 100, 0)]
    [InlineData(365, 100, 30)]
    [InlineData(1095, 100, 55)]
    // Started but not finished.
    [InlineData(180, 50, 25)]
    public void AWatchedTitleScoresAfterSixMonths(int daysAgo, int percent, int score)
    {
        var now = Added.AddYears(5);
        var movie = Decide(now, play: new() { PlexKey = "1", User = "alice", WatchedAt = now.AddDays(-daysAgo), Duration = 7200, PercentComplete = percent });
        Assert.Equal((HoldReason.None, score), (movie.Hold, movie.DeletionScore));
    }

    [Fact]
    public void AChoiceUntilADateEndsAfterThatDay()
    {
        RetentionPolicyRecord until = new() { StableKey = "tmdb:5", Policy = RetentionPolicyType.KeepUntilDate, KeepUntilDate = new(2024, 6, 1) };
        Assert.Equal(HoldReason.Kept, Decide(new(2024, 6, 1, 12, 0, 0), until).Hold);
        Assert.Equal(HoldReason.None, Decide(new(2024, 6, 2, 12, 0, 0), until).Hold);
    }
}
