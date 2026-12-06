using NetKitty.Logic.Shell;
using Xunit;

namespace NetKitty.Tests.Shell;

public class TitleBarInsetsTests
{
    [Theory]
    [InlineData(138, 1, 138)]
    [InlineData(207, 1.5, 138)]
    [InlineData(0, 1, 0)]
    public void AnInsetBecomesViewPixels(double inset, double scale, double expected) =>
        Assert.Equal(expected, TitleBarInsets.Column(inset, scale));

    [Theory]
    [InlineData(138, 0)]
    [InlineData(138, -1)]
    [InlineData(138, double.NaN)]
    [InlineData(double.NaN, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    public void AnOddWindowStateLeavesTheColumnAlone(double inset, double scale) =>
        Assert.Null(TitleBarInsets.Column(inset, scale));

    [Fact]
    public void ANegativeInsetIsNoWidthRatherThanAnError() =>
        Assert.Equal(0, TitleBarInsets.Column(-16, 1));
}
