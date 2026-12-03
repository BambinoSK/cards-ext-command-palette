using CardsExtension.Settings;
using Xunit;

namespace CardsExtension.Tests;

public sealed class SettingsTests
{
    [Theory]
    [InlineData("1", 1)]
    [InlineData("7", 7)]
    [InlineData("10", 10)]
    [InlineData("0", 1)]
    [InlineData("25", 10)]
    [InlineData(null, 3)]
    [InlineData("", 3)]
    [InlineData("many", 3)]
    public void MainSearchResults_IsANumberOfRowsFromOneToTen(string? stored, int expected)
    {
        Assert.Equal(expected, CardsSettingsManager.ParseMainSearchResults(stored));
    }
}
