using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Support;

[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "Implements IParsable<T> for route and query binding and provides strongly-typed ULID construction.")]
public sealed record UlidId<T>(Ulid Value) : TypedId<UlidId<T>, Ulid>(Value), IParsable<UlidId<T>>
{
    public DateTimeOffset Timestamp => Value.Timestamp;

    public static UlidId<T> New(DateTimeOffset? timestamp = null) => new(Ulid.New(timestamp));

    public static UlidId<T> Parse(string s, IFormatProvider? provider = null) =>
        new(Ulid.Parse(s, provider));

    public static bool TryParse(
        [NotNullWhen(true)] string? s,
        IFormatProvider? provider,
        [MaybeNullWhen(false)] out UlidId<T> result)
    {
        var parsed = Ulid.TryParse(s, provider, out var ulid);
        result = parsed ? new UlidId<T>(ulid) : null;
        return parsed;
    }

    public override string ToString() => Value.ToString();
}
