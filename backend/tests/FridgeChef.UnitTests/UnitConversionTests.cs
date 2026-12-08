using FridgeChef.Api;
using Xunit;

namespace FridgeChef.UnitTests;

public sealed class UnitConversionTests
{
    [Theory]
    [InlineData("kg", 0.5, 500)]
    [InlineData("л", 1.25, 1250)]
    [InlineData("pcs", 3, 3)]
    public void ConvertsToBaseUnits(string unit, double amount, double expected) =>
        Assert.Equal((decimal)expected, UnitConversion.ToBase((decimal)amount, unit));

    [Theory]
    [InlineData("Картофель", "картофель")]
    [InlineData("  Яйцо\t  куриное ", "яйцо куриное")]
    [InlineData("МЁД", "мед")]
    public void NormalizesNames(string input, string expected) =>
        Assert.Equal(expected, UnitConversion.Normalize(input));

    [Fact]
    public void RejectsIncompatibleUnits() =>
        Assert.Throws<ArgumentException>(() => UnitConversion.ValidatedAmount(5m, "kg", BaseUnit.Ml));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(0.0001)]
    public void RejectsInvalidQuantities(double amount) =>
        Assert.Throws<ArgumentException>(() => UnitConversion.ValidatedAmount((decimal)amount, "g", BaseUnit.G));
}
