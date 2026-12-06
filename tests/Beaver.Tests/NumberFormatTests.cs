using Beaver.Core;
using Xunit;

namespace Beaver.Tests;

public class NumberFormatTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(5, "5")]
    [InlineData(12.5, "12.5")]
    [InlineData(999.999, "999.99")]
    [InlineData(1000, "1.00K")]
    [InlineData(1234, "1.23K")]
    [InlineData(1239, "1.23K")] // truncates, never rounds up
    [InlineData(12345, "12.3K")]
    [InlineData(999999, "999K")]
    [InlineData(1_000_000, "1.00M")]
    [InlineData(1.5e9, "1.50B")]
    [InlineData(2e12, "2.00T")]
    [InlineData(-1500, "-1.50K")]
    public void Formats(double value, string expected) => Assert.Equal(expected, NumberFormat.Format(value));

    [Theory]
    [InlineData(0, "$0.00")]
    [InlineData(33.629, "$33.62")]
    [InlineData(999.999, "$999.99")]
    [InlineData(1234, "$1,234.00")]
    [InlineData(9999.999, "$9,999.99")]
    [InlineData(12345, "$12.3K")]
    [InlineData(-5.5, "-$5.50")]
    public void FormatsMoney(double value, string expected) => Assert.Equal(expected, NumberFormat.Money(value));

    [Fact]
    public void HugeNumbersUseScientific() => Assert.Equal("1.00e40", NumberFormat.Format(1e40));

    [Theory]
    [InlineData("1500", 1500)]
    [InlineData("1.5k", 1500)]
    [InlineData("2M", 2_000_000)]
    [InlineData("3qa", 3e15)]
    [InlineData("1e6", 1_000_000)]
    [InlineData("1,000", 1000)]
    public void Parses(string text, double expected)
    {
        Assert.True(NumberFormat.TryParse(text, out double v));
        Assert.Equal(expected, v, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("k")]
    public void RejectsGarbage(string text) => Assert.False(NumberFormat.TryParse(text, out _));
}
