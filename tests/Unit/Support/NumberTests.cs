using Larasharp.Framework.Support;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class NumberTests
{
    [Fact]
    public void FormatPercentageAndCurrencyRespectPrecisionAndCulture()
    {
        Assert.Equal("1,234.5", Number.Format(1234.50m));
        Assert.Equal("1,234.50", Number.Format(1234.5m, precision: 2));
        Assert.Equal("1,234.5", Number.Format(1234.500m, precision: 1, maxPrecision: 3));
        Assert.Equal("1,235", Number.Format(1234.6m, maxPrecision: 0));
        Assert.Equal("1.234,50", Number.Format(1234.5m, precision: 2, culture: CultureInfo.GetCultureInfo("de-DE")));

        Assert.Equal("10%", Number.Percentage(10));
        Assert.Equal("10.50%", Number.Percentage(10.5m, precision: 2));
        Assert.Equal("10.5%", Number.Percentage(10.50m, maxPrecision: 2));

        Assert.Equal("$1,000.00", Number.Currency(1000m));
        Assert.Equal("-$42.50", Number.Currency(-42.5m, "USD"));
        Assert.Equal("\u20AC10.00", Number.Currency(10m, "EUR"));
        Assert.Equal("\u00A310.00", Number.Currency(10m, "GBP"));
        Assert.Equal("\u00A510.00", Number.Currency(10m, "JPY"));
        Assert.Equal("\u20B110.00", Number.Currency(10m, "PHP"));
        Assert.Equal("CAD 10.00", Number.Currency(10m, "CAD"));
        Assert.Equal("$19.99", Number.Currency(new Money(19.99m, "USD")));

        Assert.Throws<ArgumentException>(() => Number.Currency(1m, "us"));
        Assert.Throws<ArgumentNullException>(() => Number.Currency((Money)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => Number.Format(1m, precision: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Number.Format(1m, maxPrecision: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Number.Format(1m, precision: 3, maxPrecision: 2));
    }

    [Fact]
    public void FileSizeAbbreviateForHumansOrdinalAndPairsCoverAllScales()
    {
        Assert.Equal("0 B", Number.FileSize(0));
        Assert.Equal("1 KB", Number.FileSize(1024));
        Assert.Equal("1.5 MB", Number.FileSize(1536 * 1024, precision: 1));
        Assert.Equal("1 GB", Number.FileSize(1024L * 1024 * 1024));
        Assert.Equal("-8 EB", Number.FileSize(long.MinValue));

        Assert.Equal("999", Number.Abbreviate(999));
        Assert.Equal("1K", Number.Abbreviate(1000));
        Assert.Equal("1.2M", Number.Abbreviate(1_230_000, precision: 1));
        Assert.Equal("-4.8B", Number.Abbreviate(-4_800_000_000, precision: 1));
        Assert.Equal("1 thousand", Number.ForHumans(1000));
        Assert.Equal("1.5 million", Number.ForHumans(1_500_000, precision: 1));
        Assert.Equal("1 trillion", Number.ForHumans(1_000_000_000_000m));
        Assert.Equal("1 quadrillion", Number.ForHumans(1_000_000_000_000_000m));

        Assert.Equal("1st", Number.Ordinal(1));
        Assert.Equal("2nd", Number.Ordinal(2));
        Assert.Equal("3rd", Number.Ordinal(3));
        Assert.Equal("4th", Number.Ordinal(4));
        Assert.Equal("11th", Number.Ordinal(11));
        Assert.Equal("12th", Number.Ordinal(12));
        Assert.Equal("13th", Number.Ordinal(13));
        Assert.Equal("21st", Number.Ordinal(21));
        Assert.Equal("-2nd", Number.Ordinal(-2));

        Assert.Equal(
            [(0m, 24m), (25m, 49m), (50m, 74m), (75m, 100m)],
            Number.Pairs(100, 25));
        Assert.Equal(
            [(0m, 25m), (25m, 50m)],
            Number.Pairs(50, 25, offset: 0));
        Assert.Empty(Number.Pairs(10, 5, start: 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => Number.Pairs(10, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Number.Pairs(5, 1, start: 10));
    }

    [Fact]
    public void ToDecimalKeepsTheDigitsThatTheNumberShows()
    {
        Assert.Equal(19.99m, Number.ToDecimal(19.99d));
        Assert.Equal(1234567890.99m, Number.ToDecimal(1234567890.99d));
        Assert.Equal(-0.1m, Number.ToDecimal(-0.1f));
        Assert.Equal(1152921504606846976m, Number.ToDecimal(1152921504606846976d));
        Assert.Equal(16777216m, Number.ToDecimal(16777216f));
        Assert.Equal(0m, Number.ToDecimal(1e-300d));
        Assert.Throws<OverflowException>(() => Number.ToDecimal(double.NaN));
        Assert.Throws<OverflowException>(() => Number.ToDecimal(double.MaxValue));
        Assert.Throws<OverflowException>(() => Number.ToDecimal(float.PositiveInfinity));
    }
}
