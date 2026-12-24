using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

/// <summary>
/// A 128-bit Universally Unique Lexicographically Sortable Identifier (ULID).
/// Formats as 26 lowercase Crockford Base32 characters by default (<c>"U"</c> for uppercase),
/// parses case-insensitively, and sorts in the same ordinal order as its string representation.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
[JsonConverter(typeof(UlidJsonConverter))]
public readonly struct Ulid :
    IEquatable<Ulid>,
    IComparable<Ulid>,
    IComparable,
    ISpanParsable<Ulid>,
    ISpanFormattable,
    IUtf8SpanFormattable
{
    private readonly ulong high;
    private readonly ulong low;

    internal Ulid(ulong high, ulong low)
    {
        this.high = high;
        this.low = low;
    }

    /// <summary>The all-zero ULID (<c>00000000000000000000000000</c>).</summary>
    public static Ulid Empty => default;

    /// <summary>The minimum possible ULID value (<c>00000000000000000000000000</c>).</summary>
    public static Ulid MinValue => default;

    /// <summary>The maximum possible ULID value (<c>7zzzzzzzzzzzzzzzzzzzzzzzzz</c>).</summary>
    public static Ulid MaxValue => new(ulong.MaxValue, ulong.MaxValue);

    /// <summary>
    /// The UTC millisecond timestamp encoded in the high 48 bits.
    /// Throws <see cref="ArgumentOutOfRangeException"/> when the encoded 48-bit millisecond timestamp exceeds <see cref="DateTimeOffset.MaxValue"/> (year 9999).
    /// </summary>
    public DateTimeOffset Timestamp => DateTimeOffset.FromUnixTimeMilliseconds((long)(high >> 16));

    /// <summary>
    /// Creates a new monotonic ULID using cryptographic randomness.
    /// When <paramref name="timestamp"/> is omitted, uses the current UTC wall clock and keeps
    /// IDs strictly increasing within the process even within the same millisecond or if the clock steps back.
    /// When <paramref name="timestamp"/> is supplied, preserves the exact millisecond and increments the random part on repeated calls for that millisecond.
    /// </summary>
    public static Ulid New(DateTimeOffset? timestamp = null) => UlidGenerator.Shared.New(timestamp);

    public static Ulid Parse(string s, IFormatProvider? provider = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Parse(s.AsSpan(), provider);
    }

    public static Ulid Parse(ReadOnlySpan<char> s, IFormatProvider? provider = null) =>
        UlidCodec.TryParse(s, out var result)
            ? result
            : throw new FormatException($"Value '{s}' is not a valid ULID.");

    public static bool TryParse([NotNullWhen(true)] string? s, out Ulid result) =>
        TryParse(s, provider: null, out result);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out Ulid result)
    {
        if (s is null)
        {
            result = default;
            return false;
        }

        return UlidCodec.TryParse(s.AsSpan(), out result);
    }

    public static bool TryParse(ReadOnlySpan<char> s, out Ulid result) =>
        UlidCodec.TryParse(s, out result);

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Ulid result) =>
        UlidCodec.TryParse(s, out result);

    /// <summary>
    /// Creates a <see cref="Ulid"/> from the 16 big-endian RFC 4122 bytes of <paramref name="value"/>.
    /// Note that <see cref="Guid.CompareTo(Guid)"/> uses .NET's mixed-endian field layout and database <c>uuid</c>
    /// ordering depends on the database engine.
    /// </summary>
    public static Ulid FromGuid(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        return new Ulid(
            BinaryPrimitives.ReadUInt64BigEndian(bytes[..8]),
            BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]));
    }

    /// <summary>
    /// Converts this ULID to a <see cref="Guid"/> using big-endian RFC 4122 byte order so byte order matches ULID order.
    /// Note that <see cref="Guid.CompareTo(Guid)"/> uses .NET's mixed-endian field layout and database <c>uuid</c>
    /// ordering depends on the database engine.
    /// </summary>
    public Guid ToGuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(bytes[..8], high);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], low);
        return new Guid(bytes, bigEndian: true);
    }

    public bool Equals(Ulid other) => high == other.high && low == other.low;

    public override bool Equals(object? obj) => obj is Ulid other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(high, low);

    public int CompareTo(Ulid other)
    {
        var order = high.CompareTo(other.high);
        return order != 0 ? order : low.CompareTo(other.low);
    }

    int IComparable.CompareTo(object? obj) => obj switch
    {
        null => 1,
        Ulid other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type {nameof(Ulid)}.", nameof(obj)),
    };

    /// <summary>Formats this ULID as 26 lowercase Crockford Base32 characters.</summary>
    public override string ToString() => UlidCodec.FormatString(high, low, uppercase: false);

    /// <summary>
    /// Formats this ULID using <c>"L"</c>, <see langword="null"/>, or empty for lowercase,
    /// or <c>"U"</c> for uppercase. Throws <see cref="FormatException"/> for any other format string.
    /// </summary>
    public string ToString(string? format, IFormatProvider? formatProvider = null) =>
        UlidCodec.FormatString(high, low, UlidCodec.ResolveUppercase(format.AsSpan()));

    public bool TryFormat(
        Span<char> destination,
        out int charsWritten,
        ReadOnlySpan<char> format = default,
        IFormatProvider? provider = null) =>
        UlidCodec.TryFormatChars(high, low, destination, UlidCodec.ResolveUppercase(format), out charsWritten);

    public bool TryFormat(
        Span<byte> utf8Destination,
        out int bytesWritten,
        ReadOnlySpan<char> format = default,
        IFormatProvider? provider = null) =>
        UlidCodec.TryFormatUtf8(high, low, utf8Destination, UlidCodec.ResolveUppercase(format), out bytesWritten);

    public static bool operator ==(Ulid left, Ulid right) => left.Equals(right);
    public static bool operator !=(Ulid left, Ulid right) => !left.Equals(right);
    public static bool operator <(Ulid left, Ulid right) => left.CompareTo(right) < 0;
    public static bool operator <=(Ulid left, Ulid right) => left.CompareTo(right) <= 0;
    public static bool operator >(Ulid left, Ulid right) => left.CompareTo(right) > 0;
    public static bool operator >=(Ulid left, Ulid right) => left.CompareTo(right) >= 0;
}
