using Statsarr.Helpers;
using Xunit;

namespace Statsarr.Tests.Storage;

public class FormattingHelperTests
{
    [Theory]
    [InlineData(1023L, 1023, "B")]
    [InlineData(1024L, 1, "KiB")]
    [InlineData(1_000_000_000L, 953.67, "MiB")]
    [InlineData(1L << 30, 1, "GiB")]
    [InlineData(47_993_732_796_416L, 43.65, "TiB")]
    public void FormatSize_UsesBinaryMathWithBinaryLabels(long bytes, double value, string unit) =>
        Assert.Equal($"{value:N2}\u00A0{unit}", FormattingHelper.FormatSize(bytes));
}
