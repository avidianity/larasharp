using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Larasharp.Framework.Support;

internal sealed class UlidGenerator
{
    private static readonly UInt128 MaxRandom = new(ushort.MaxValue, ulong.MaxValue);

    private readonly Lock gate = new();
    private readonly Func<long> getUnixTimeMilliseconds;
    private readonly Action<Span<byte>> fillRandom;

    private long lastWallMs = -1;
    private ushort lastWallHigh;
    private ulong lastWallLow;

    private bool hasLastExplicit;
    private long lastExplicitMs;
    private ushort lastExplicitHigh;
    private ulong lastExplicitLow;

    internal UlidGenerator(
        Func<long>? getUnixTimeMilliseconds = null,
        Action<Span<byte>>? fillRandom = null)
    {
        this.getUnixTimeMilliseconds = getUnixTimeMilliseconds ?? DefaultUnixTimeMilliseconds;
        this.fillRandom = fillRandom ?? RandomNumberGenerator.Fill;
    }

    private static long DefaultUnixTimeMilliseconds() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal static UlidGenerator Shared { get; } = new();

    internal Ulid New(DateTimeOffset? timestamp = null) =>
        timestamp is { } explicitTimestamp
            ? NewExplicit(explicitTimestamp)
            : NewWallClock();

    internal ExplicitState CaptureExplicitState()
    {
        lock (gate)
            return new ExplicitState(hasLastExplicit, lastExplicitMs, lastExplicitHigh, lastExplicitLow);
    }

    /// <summary>Continues after a captured state, at a random distance so that IDs created since the capture at the same instant are not repeated.</summary>
    internal void RestoreExplicitState(ExplicitState state)
    {
        lock (gate)
        {
            hasLastExplicit = state.HasLast;
            lastExplicitMs = state.LastMs;
            var last = new UInt128(state.LastHigh, state.LastLow);
            var next = UInt128.Min(last + (NextRandom().Low >> 16), MaxRandom);
            lastExplicitHigh = (ushort)(next >> 64);
            lastExplicitLow = (ulong)next;
        }
    }

    internal readonly record struct ExplicitState(bool HasLast, long LastMs, ushort LastHigh, ulong LastLow);

    private Ulid NewWallClock()
    {
        var nowMs = ValidateUnixMilliseconds(getUnixTimeMilliseconds(), null);
        lock (gate)
        {
            if (nowMs > lastWallMs)
            {
                (lastWallHigh, lastWallLow) = NextRandom();
                lastWallMs = nowMs;
            }
            else
            {
                IncrementRandom(ref lastWallHigh, ref lastWallLow);
            }

            return FromParts(lastWallMs, lastWallHigh, lastWallLow);
        }
    }

    private Ulid NewExplicit(DateTimeOffset timestamp)
    {
        var unixMs = ValidateUnixMilliseconds(timestamp.ToUnixTimeMilliseconds(), timestamp);
        lock (gate)
        {
            if (hasLastExplicit && unixMs == lastExplicitMs)
            {
                IncrementRandom(ref lastExplicitHigh, ref lastExplicitLow);
            }
            else
            {
                (lastExplicitHigh, lastExplicitLow) = NextRandom();
                lastExplicitMs = unixMs;
                hasLastExplicit = true;
            }

            return FromParts(lastExplicitMs, lastExplicitHigh, lastExplicitLow);
        }
    }

    private (ushort High, ulong Low) NextRandom()
    {
        Span<byte> random = stackalloc byte[10];
        fillRandom(random);
        return (BinaryPrimitives.ReadUInt16BigEndian(random[..2]), BinaryPrimitives.ReadUInt64BigEndian(random[2..]));
    }

    private static void IncrementRandom(ref ushort randomHigh, ref ulong randomLow)
    {
        if (randomLow != ulong.MaxValue)
        {
            randomLow++;
            return;
        }

        if (randomHigh != ushort.MaxValue)
        {
            randomLow = 0;
            randomHigh++;
            return;
        }

        throw new OverflowException("ULID random component overflowed within the same millisecond.");
    }

    private static long ValidateUnixMilliseconds(long unixMs, DateTimeOffset? timestamp)
    {
        if (unixMs is < 0 or > UlidCodec.MaxUnixMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(timestamp), timestamp, "Timestamp is out of ULID range.");
        return unixMs;
    }

    private static Ulid FromParts(long unixMs, ushort randomHigh, ulong randomLow) =>
        new(((ulong)unixMs << 16) | randomHigh, randomLow);
}
