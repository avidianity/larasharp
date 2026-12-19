namespace Larasharp.Framework.Support;

public sealed record Money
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

    public Money Add(Money other) => new(Amount + CheckedAmount(other), Currency);
    public Money Subtract(Money other) => new(Amount - CheckedAmount(other), Currency);

    public static Money operator +(Money left, Money right) =>
        (left ?? throw new ArgumentNullException(nameof(left))).Add(right);

    public static Money operator -(Money left, Money right) =>
        (left ?? throw new ArgumentNullException(nameof(left))).Subtract(right);

    private decimal CheckedAmount(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Currency == other.Currency ? other.Amount : throw new InvalidOperationException("Different currencies.");
    }
}
