namespace Larasharp.Platform.Core;

public sealed class Clock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => Now();

    private DateTimeOffset? frozen;

    public DateTimeOffset Now() => frozen ?? DateTimeOffset.UtcNow;

    public DateOnly Today() => DateOnly.FromDateTime(Now().UtcDateTime);

    public void Freeze(DateTimeOffset instant) => frozen = instant.ToUniversalTime();

    public void Advance(TimeSpan duration) =>
        frozen = (frozen ?? throw new InvalidOperationException("Freeze the clock first.")).Add(duration);

    public EntityId<T> NewId<T>() => new(Guid.CreateVersion7(Now()));

    public void Resume() => frozen = null;
}

public sealed record EntityId<T>
{
    public EntityId(Guid value)
    {
        if (value.Version != 7 || value.Variant is < 8 or > 11)
            throw new ArgumentException("Expected a UUID v7.", nameof(value));
        Value = value;
    }

    public Guid Value { get; }
}

public sealed record LegacyId<T>(int Value);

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

public sealed class Secret(string value)
{
    private readonly string value = value ?? throw new ArgumentNullException(nameof(value));

    public string Reveal() => value;

    public override string ToString() => "***";
}
