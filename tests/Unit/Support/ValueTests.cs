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
}
