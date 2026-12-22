using System.Globalization;

namespace Larasharp.Framework.Support;

public sealed record Money : IComparable<Money>, IComparable
{
    public Money(decimal amount, string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            throw new ArgumentException("Expected a three-letter uppercase currency.", nameof(currency));
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }
    public string Currency { get; }
    public bool IsZero => Amount == 0m;
    public bool IsPositive => Amount > 0m;
    public bool IsNegative => Amount < 0m;

    public static Money Zero(string currency) => new(0m, currency);

    public Money Add(Money other) => new(Amount + CheckedAmount(other), Currency);
    public Money Subtract(Money other) => new(Amount - CheckedAmount(other), Currency);
    public Money Negate() => new(-Amount, Currency);
    public Money Abs() => new(Math.Abs(Amount), Currency);
    public Money Multiply(decimal factor) => new(Amount * factor, Currency);
    public Money Divide(decimal divisor) => new(Amount / divisor, Currency);
    public Money Round(int decimals = 2, MidpointRounding mode = MidpointRounding.ToEven) =>
        new(Math.Round(Amount, decimals, mode), Currency);

    public int CompareTo(Money? other) => other is null ? 1 : Amount.CompareTo(CheckedAmount(other));

    int IComparable.CompareTo(object? obj) => obj switch
    {
        null => 1,
        Money other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type {nameof(Money)}.", nameof(obj)),
    };

    public override string ToString() => $"{Amount.ToString(CultureInfo.InvariantCulture)} {Currency}";

    public static Money operator +(Money left, Money right) =>
        (left ?? throw new ArgumentNullException(nameof(left))).Add(right);

    public static Money operator -(Money left, Money right) =>
        (left ?? throw new ArgumentNullException(nameof(left))).Subtract(right);

    public static Money operator -(Money value) =>
        (value ?? throw new ArgumentNullException(nameof(value))).Negate();

    public static Money operator *(Money left, decimal factor) =>
        (left ?? throw new ArgumentNullException(nameof(left))).Multiply(factor);

    public static Money operator *(decimal factor, Money right) =>
        (right ?? throw new ArgumentNullException(nameof(right))).Multiply(factor);

    public static Money operator /(Money left, decimal divisor) =>
        (left ?? throw new ArgumentNullException(nameof(left))).Divide(divisor);

    public static bool operator <(Money? left, Money? right) =>
        left is null ? right is not null : left.CompareTo(right) < 0;

    public static bool operator <=(Money? left, Money? right) =>
        left is null || left.CompareTo(right) <= 0;

    public static bool operator >(Money? left, Money? right) =>
        left is not null && left.CompareTo(right) > 0;

    public static bool operator >=(Money? left, Money? right) =>
        left is null ? right is null : left.CompareTo(right) >= 0;

    private decimal CheckedAmount(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Currency == other.Currency ? other.Amount : throw new InvalidOperationException("Different currencies.");
    }
}
