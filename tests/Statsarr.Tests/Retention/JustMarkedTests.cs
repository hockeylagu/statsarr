using Statsarr.Data;
using Statsarr.Models;
using Xunit;

namespace Statsarr.Tests.Retention;

public class JustMarkedTests
{
    private static MatchedMediaEntry Row(string name, int rank, RetentionPolicyType policy = RetentionPolicyType.Standard) =>
        new() { FileName = name, CleanupRank = rank, RetentionPolicy = policy };

    [Fact]
    public void ARowStaysInItsPlaceFromMarkToUnmark()
    {
        var kept = new JustMarked();
        kept.Update(JustMarked.Unmarked([Row("a", 0), Row("b", 1), Row("old", 2, RetentionPolicyType.Delete)]),
            [Row("a", 0), Row("b", 7, RetentionPolicyType.Delete), Row("old", 5, RetentionPolicyType.Delete), Row("not listed", 6, RetentionPolicyType.Delete)]);
        Assert.True(kept.Contains(Row("b", 0)));
        Assert.All(["a", "old", "not listed"], name => Assert.False(kept.Contains(Row(name, 0))));

        // Also after another change or a sync.
        var marked = Row("b", 9, RetentionPolicyType.Delete);
        kept.Update(JustMarked.Unmarked([marked]), [marked]);
        Assert.True(kept.Contains(marked));
        Assert.Equal(1, marked.CleanupRank);

        kept.Update([], [Row("b", 1)]);
        Assert.False(kept.Contains(marked));
    }

    [Fact]
    public void AMarkThatIsShownAtOnceKeepsItsPlaceToo()
    {
        var (row, old) = (Row("a", 3), Row("old", 4, RetentionPolicyType.Delete));
        row.Decide(RetentionPolicyType.Delete);
        old.Decide(RetentionPolicyType.Delete);
        Assert.True(row.JustDecided);
        Assert.False(old.JustDecided);

        var (loaded, oldLoaded) = (Row("a", 0, RetentionPolicyType.Delete), Row("old", 1, RetentionPolicyType.Delete));
        var kept = new JustMarked();
        kept.Update(JustMarked.Unmarked([row, old]), [loaded, oldLoaded]);
        Assert.True(kept.Contains(loaded));
        Assert.Equal(3, loaded.CleanupRank);
        Assert.False(kept.Contains(oldLoaded));
    }

    [Fact]
    public void OtherFiltersStartOver()
    {
        var kept = new JustMarked();
        kept.Update(JustMarked.Unmarked([Row("a", 0)]), [Row("a", 0, RetentionPolicyType.Delete)]);
        kept.Clear();
        Assert.False(kept.Contains(Row("a", 0)));
    }
}
