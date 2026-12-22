using Larasharp.Framework.Authorization;
using Larasharp.Framework.Support;
using System.Globalization;
using System.Text.Json;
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
    public void MoneySupportsArithmeticRoundingComparisonsAndGuards()
    {
        var price = new Money(2.50m, "USD");
        var zero = Money.Zero("USD");
        Assert.True(zero.IsZero);
        Assert.False(zero.IsPositive);
        Assert.False(zero.IsNegative);
        Assert.True(price.IsPositive);
        Assert.True((-price).IsNegative);

        Assert.Equal(new Money(-1.25m, "USD"), price - new Money(3.75m, "USD"));
        Assert.Equal(new Money(2.50m, "USD"), (-price).Abs());
        Assert.Equal(new Money(7.50m, "USD"), price * 3m);
        Assert.Equal(new Money(7.50m, "USD"), 3m * price);
        Assert.Equal(new Money(1.25m, "USD"), price / 2m);
        Assert.Equal(new Money(1.26m, "USD"), new Money(1.255m, "USD").Round(2, MidpointRounding.AwayFromZero));
        Assert.Equal("2.50 USD", price.ToString());

        AssertOrdered(zero, price);
        Assert.True(zero < price && zero <= price && price > zero && price >= zero);
        Assert.True((Money?)null < zero && (Money?)null <= zero && !((Money?)null > zero));
        Assert.True((Money?)null >= (Money?)null);

        Assert.Throws<ArgumentNullException>(() => (Money)null! + price);
        Assert.Throws<ArgumentNullException>(() => (Money)null! - price);
        Assert.Throws<ArgumentNullException>(() => -(Money)null!);
        Assert.Throws<ArgumentNullException>(() => (Money)null! * 2m);
        Assert.Throws<ArgumentNullException>(() => 2m * (Money)null!);
        Assert.Throws<ArgumentNullException>(() => (Money)null! / 2m);
        Assert.Throws<ArgumentNullException>(() => price + null!);
        Assert.Throws<DivideByZeroException>(() => price / 0m);
        Assert.Throws<InvalidOperationException>(() => price + new Money(1m, "EUR"));
        Assert.Throws<InvalidOperationException>(() => price.CompareTo(new Money(2.50m, "EUR")));
    }

    [Fact]
    public void SecretUsesConstantTimeEqualityAndBlocksJsonSerialization()
    {
        var first = new Secret("top-secret");
        var same = new Secret("top-secret");
        var other = new Secret("different");
        var empty = new Secret(string.Empty);

        Assert.False(first.IsEmpty);
        Assert.True(empty.IsEmpty);
        Assert.True(first.Matches("top-secret"));
        Assert.False(first.Matches("different"));
        Assert.False(first.Matches(null));

        var missing = NullSecret();
        Assert.True(first == same);
        Assert.False(first != same);
        Assert.True(first != other);
        Assert.True(first.Equals((object)same));
        Assert.False(first.Equals((object)"top-secret"));
        Assert.False(first.Equals(missing));
        Assert.True(missing == NullSecret());
        Assert.False(missing == first);
        Assert.Equal(first.GetHashCode(), same.GetHashCode());

        Assert.Throws<ArgumentNullException>(() => new Secret(null!));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize(first));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Deserialize<Secret>("\"x\""));
    }

    [Fact]
    public void EntityIdAndLegacyIdSupportParsingComparisonAndFormatting()
    {
        var t1 = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(5);
        var first = EntityId<Actor>.New(t1);
        var second = EntityId<Actor>.New(t2);
        var fresh = EntityId<Actor>.New();

        Assert.Equal(t1, first.Timestamp);
        Assert.Equal(7, fresh.Value.Version);
        Assert.Equal(first.Value.ToString("D"), first.ToString());
        AssertParsable(first, first.ToString(), "invalid");
        Assert.False(EntityId<Actor>.TryParse(Guid.NewGuid().ToString("D"), null, out _));
        AssertOrdered(first, second);
        Assert.True(first < second && first <= second && second > first && second >= first);
        Assert.True((EntityId<Actor>?)null < first && (EntityId<Actor>?)null <= first);
        Assert.False((EntityId<Actor>?)null > first);
        Assert.True((EntityId<Actor>?)null >= (EntityId<Actor>?)null);
        Assert.True(first > (EntityId<Actor>?)null && first >= (EntityId<Actor>?)null);

        var legacy1 = new LegacyId<Actor>(42);
        var legacy2 = new LegacyId<Actor>(99);
        Assert.Equal("42", legacy1.ToString());
        AssertParsable(legacy1, "42", "abc");
        AssertOrdered(legacy1, legacy2);
        Assert.True(legacy1 < legacy2 && legacy1 <= legacy2 && legacy2 > legacy1 && legacy2 >= legacy1);
    }

    private static void AssertParsable<T>(T expected, string valid, string invalid)
        where T : IParsable<T>
    {
        Assert.Equal(expected, T.Parse(valid, CultureInfo.InvariantCulture));
        Assert.True(T.TryParse(valid, null, out var parsed));
        Assert.Equal(expected, parsed);
        Assert.False(T.TryParse(invalid, null, out _));
        Assert.Throws<FormatException>(() => T.Parse(invalid, CultureInfo.InvariantCulture));
        Assert.Throws<ArgumentNullException>(() => T.Parse(null!, CultureInfo.InvariantCulture));
    }

    private static void AssertOrdered<T>(T smaller, T larger)
        where T : class, IComparable<T>, IComparable
    {
        Assert.True(smaller.CompareTo(larger) < 0);
        Assert.True(larger.CompareTo(smaller) > 0);
        Assert.Equal(0, smaller.CompareTo(smaller));
        Assert.Equal(1, smaller.CompareTo(null));
        Assert.Equal(1, ((IComparable)smaller).CompareTo(null));
        Assert.Equal(0, ((IComparable)smaller).CompareTo(smaller));
        Assert.Throws<ArgumentException>(() => ((IComparable)smaller).CompareTo("bad"));
    }

    private static Secret? NullSecret() => null;
}
