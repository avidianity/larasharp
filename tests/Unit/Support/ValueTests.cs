using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class ValueTests
{
    [Fact(DisplayName = "Larasharp.Tests.Unit.CoreTests.CurrencyAndSecrets")]
    public void CurrencyAndSecrets()
    {
        var price = new Money(1.05m, "USD");
        Assert.Equal(2.10m, (price + price).Amount);
        Assert.Throws<InvalidOperationException>(() => price - new Money(2, "EUR"));
        Assert.Equal("***", $"{new Secret("private")}");
    }

    [Theory]
    [InlineData("US")]
    [InlineData("usd")]
    [InlineData("US1")]
    [InlineData("EURO")]
    public void CurrencyRequiresThreeUppercaseLetters(string currency) =>
        Assert.Throws<ArgumentException>(() => new Money(1m, currency));

    [Fact]
    public void MoneyRejectsNullOperandsAndCurrencyMismatch()
    {
        var price = new Money(2.50m, "USD");
        Assert.Equal(new Money(-1.25m, "USD"), price - new Money(3.75m, "USD"));
        Assert.Throws<ArgumentNullException>(() => (Money)null! + price);
        Assert.Throws<ArgumentNullException>(() => (Money)null! - price);
        Assert.Throws<ArgumentNullException>(() => price + null!);
        Assert.Throws<InvalidOperationException>(() => price + new Money(1m, "EUR"));
        Assert.Throws<ArgumentNullException>(() => new Secret(null!));
    }
}
