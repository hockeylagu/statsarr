using Statsarr.Components.Dashboard;
using Xunit;

namespace Statsarr.Tests.Dashboard;

public class CardHeightTests
{
    [Theory]
    // Six suggestions here and fifteen there are as tall, so the lines below them decide.
    [InlineData(6, 6, 2)]
    [InlineData(6, 2, 0)]
    [InlineData(6, 1, 0)]
    // Fewer shows leave more room, and more shows than suggestions leave none.
    [InlineData(3, 6, 4)]
    [InlineData(0, 6, 5)]
    public void FillsTheRoomBesideTheOtherCard(int shows, int lines, int expected) =>
        Assert.Equal(expected, CardHeight.Fitting(CardHeight.List(15, true) + CardHeight.Lines(lines) - CardHeight.List(shows, true) - CardHeight.Lines(1)));

    [Fact]
    public void ATallerCardHasNoRoom() => Assert.Equal(0, CardHeight.Fitting(-500));
}
