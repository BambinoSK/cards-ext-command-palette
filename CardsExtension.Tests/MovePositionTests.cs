// Target positions for Move up / Move down of cards and lists.

using CardsExtension.Helpers;
using Xunit;

namespace CardsExtension.Tests;

public sealed class MovePositionTests
{
    private static readonly double[] Positions = [100, 200, 300, 400];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Up_IntoTheFirstSlot_SendsTop(int index)
    {
        var (pos, estimate) = MovePosition.Up(Positions, index);

        Assert.Equal("top", pos);
        Assert.Equal(99, estimate);
    }

    [Fact]
    public void Up_LandsBetweenTheTwoItemsAbove()
    {
        Assert.Equal(("150", 150.0), MovePosition.Up(Positions, 2));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Down_IntoTheLastSlot_SendsBottom(int index)
    {
        var (pos, estimate) = MovePosition.Down(Positions, index);

        Assert.Equal("bottom", pos);
        Assert.Equal(401, estimate);
    }

    [Fact]
    public void Down_LandsBetweenTheTwoItemsBelow()
    {
        Assert.Equal(("250", 250.0), MovePosition.Down(Positions, 0));
    }

    [Fact]
    public void Midpoint_UsesInvariantCulture()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("1.5", MovePosition.Up([1, 2, 3], 2).Pos);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }
}
