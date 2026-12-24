using Larasharp.Framework.Support;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed partial class UlidTests
{
    private readonly struct Tag;

    private sealed record UlidEnvelope(Ulid Id, Ulid? OptionalId, Dictionary<Ulid, string> Labels);

    private sealed record TypedIdEnvelope(
        UlidId<Tag> UlidId,
        EntityId<Tag> EntityId,
        LegacyId<Tag> LegacyId,
        Dictionary<UlidId<Tag>, string> ByUlid,
        Dictionary<EntityId<Tag>, string> ByEntity);

    [JsonSerializable(typeof(Ulid))]
    [JsonSerializable(typeof(UlidEnvelope))]
    [JsonSerializable(typeof(UlidId<Tag>))]
    [JsonSerializable(typeof(EntityId<Tag>))]
    [JsonSerializable(typeof(LegacyId<Tag>))]
    [JsonSerializable(typeof(TypedIdEnvelope))]
    private sealed partial class UlidJsonContext : JsonSerializerContext;

    [Fact]
    public void SizeIsSixteenBytesAndSpecVectorsMatch()
    {
        Assert.Equal(16, Unsafe.SizeOf<Ulid>());

        Assert.Equal("00000000000000000000000000", Ulid.Empty.ToString());
        Assert.Equal("00000000000000000000000000", Ulid.MinValue.ToString());
        Assert.Equal("00000000000000000000000000", Ulid.Empty.ToString("U", CultureInfo.InvariantCulture));
        Assert.Equal(DateTimeOffset.UnixEpoch, Ulid.MinValue.Timestamp);
        Assert.Equal(Guid.Empty, Ulid.MinValue.ToGuid());
        Assert.Equal(Ulid.MinValue, Ulid.FromGuid(Guid.Empty));

        Assert.Equal("7zzzzzzzzzzzzzzzzzzzzzzzzz", Ulid.MaxValue.ToString());
        Assert.Equal("7ZZZZZZZZZZZZZZZZZZZZZZZZZ", Ulid.MaxValue.ToString("U", CultureInfo.InvariantCulture));
        var maxGuid = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        Assert.Equal(maxGuid, Ulid.MaxValue.ToGuid());
        Assert.Equal(Ulid.MaxValue, Ulid.FromGuid(maxGuid));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = Ulid.MaxValue.Timestamp);

        // ULID specification vector: timestamp 1469918176385 ms = 2016-07-30T22:36:16.385Z
        var spec = Ulid.Parse("01ARYZ6S41TSV4RRFFQ69G5FAV", CultureInfo.InvariantCulture);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1469918176385), spec.Timestamp);
        Assert.Equal("01aryz6s41tsv4rrffq69g5fav", spec.ToString());
        Assert.Equal("01ARYZ6S41TSV4RRFFQ69G5FAV", spec.ToString("U", CultureInfo.InvariantCulture));
        Assert.Equal("01aryz6s41tsv4rrffq69g5fav", spec.ToString("L", CultureInfo.InvariantCulture));
        Assert.Equal("01aryz6s41tsv4rrffq69g5fav", spec.ToString("", CultureInfo.InvariantCulture));
        Assert.Equal("01aryz6s41tsv4rrffq69g5fav", spec.ToString(null, CultureInfo.InvariantCulture));
        Assert.Equal(spec, Ulid.Parse("01aryz6s41tsv4rrffq69g5fav", CultureInfo.InvariantCulture));
        Assert.Equal(spec, Ulid.Parse("01aRyZ6s41TsV4rRfFq69g5FaV".AsSpan(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void RoundTripsStringGuidJsonUtf8AndSourceGeneratedContext()
    {
        Span<char> chars = stackalloc char[26];
        Span<byte> utf8 = stackalloc byte[26];
        for (var i = 0; i < 64; i++)
        {
            var id = Ulid.New();
            var lower = id.ToString();
            var upper = id.ToString("U", CultureInfo.InvariantCulture);

            Assert.Equal(26, lower.Length);
            Assert.All(lower, static ch => Assert.False(char.IsUpper(ch)));
            Assert.Equal(upper, lower.ToUpperInvariant());
            Assert.Equal(id, Ulid.Parse(lower, CultureInfo.InvariantCulture));
            Assert.Equal(id, Ulid.Parse(upper, CultureInfo.InvariantCulture));
            Assert.Equal(id, Ulid.FromGuid(id.ToGuid()));

            Assert.True(id.TryFormat(chars, out var charsWritten, default, CultureInfo.InvariantCulture));
            Assert.Equal(26, charsWritten);
            Assert.Equal(lower, new string(chars));
            Assert.True(id.TryFormat(chars, out charsWritten, "U", CultureInfo.InvariantCulture));
            Assert.Equal(upper, new string(chars));
            Assert.False(id.TryFormat(chars[..25], out charsWritten, default, CultureInfo.InvariantCulture));
            Assert.Equal(0, charsWritten);

            Assert.True(id.TryFormat(utf8, out var bytesWritten, default, CultureInfo.InvariantCulture));
            Assert.Equal(26, bytesWritten);
            Assert.Equal(lower, Encoding.UTF8.GetString(utf8));
            Assert.True(id.TryFormat(utf8, out bytesWritten, "U", CultureInfo.InvariantCulture));
            Assert.Equal(upper, Encoding.UTF8.GetString(utf8));
            Assert.False(id.TryFormat(utf8[..25], out bytesWritten, default, CultureInfo.InvariantCulture));
            Assert.Equal(0, bytesWritten);

            var json = JsonSerializer.Serialize(id);
            Assert.Equal($"\"{lower}\"", json);
            Assert.Equal(id, JsonSerializer.Deserialize<Ulid>(json));
            Assert.Equal(id, JsonSerializer.Deserialize<Ulid>($"\"{upper}\""));

            var aotJson = JsonSerializer.Serialize(id, UlidJsonContext.Default.Ulid);
            Assert.Equal(json, aotJson);
            Assert.Equal(id, JsonSerializer.Deserialize(aotJson, UlidJsonContext.Default.Ulid));
        }

        var first = Ulid.New();
        var second = Ulid.New();
        var envelope = new UlidEnvelope(first, second, new Dictionary<Ulid, string> { [first] = "one", [second] = "two" });
        var envelopeJson = JsonSerializer.Serialize(envelope, UlidJsonContext.Default.UlidEnvelope);
        Assert.Contains($"\"{first}\":\"one\"", envelopeJson, StringComparison.Ordinal);
        var restored = JsonSerializer.Deserialize(envelopeJson, UlidJsonContext.Default.UlidEnvelope)!;
        Assert.Equal(first, restored.Id);
        Assert.Equal(second, restored.OptionalId);
        Assert.Equal("one", restored.Labels[first]);
        Assert.Equal("two", restored.Labels[second]);
    }

    [Fact]
    public void SortOrderMatchesOrdinalLowercaseStringOrder()
    {
        var values = new Ulid[100];
        var baseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < values.Length; i++)
            values[i] = Ulid.New(baseTime.AddMilliseconds((i * 37) % 1000));

        var sortedByUlid = values.Order().ToArray();
        var sortedByString = values.OrderBy(static id => id.ToString(), StringComparer.Ordinal).ToArray();
        Assert.Equal(sortedByString, sortedByUlid);

        for (var i = 1; i < sortedByUlid.Length; i++)
        {
            var prev = sortedByUlid[i - 1];
            var next = sortedByUlid[i];
            Assert.True(prev < next);
            Assert.True(prev <= next);
            Assert.True(next > prev);
            Assert.True(next >= prev);
            Assert.True(prev != next);
            Assert.Equal(1, ((IComparable)prev).CompareTo(null));
            Assert.Equal(-1, Math.Sign(((IComparable)prev).CompareTo(next)));
        }

        Assert.Throws<ArgumentException>(() => ((IComparable)Ulid.Empty).CompareTo("not-a-ulid"));
    }

    [Fact]
    public void ParallelGenerationIsMonotonicAndDuplicateFree()
    {
        var threads = 6;
        var perThread = 1000;
        var results = new Ulid[threads][];
        Parallel.For(0, threads, t =>
        {
            var local = new Ulid[perThread];
            for (var i = 0; i < perThread; i++)
                local[i] = Ulid.New();
            results[t] = local;
        });

        var all = new HashSet<Ulid>(threads * perThread);
        foreach (var local in results)
        {
            for (var i = 0; i < local.Length; i++)
            {
                Assert.True(all.Add(local[i]));
                if (i > 0)
                    Assert.True(local[i - 1] < local[i]);
            }
        }

        Assert.Equal(threads * perThread, all.Count);
    }

    [Fact]
    public void GeneratorHandlesBackwardsClockCarryOverflowAndExplicitTimestamps()
    {
        long nowMs = 1_700_000_000_000L;
        byte[] nextBytes = [0x00, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFE];
        var generator = new UlidGenerator(() => nowMs, span => nextBytes.CopyTo(span));

        var first = generator.New();
        // Same millisecond increments low
        var second = generator.New();
        Assert.True(first < second);
        Assert.Equal(first.Timestamp, second.Timestamp);

        // Backwards clock keeps lastWallMs and carries from low == ulong.MaxValue into high
        nowMs -= 5_000;
        var third = generator.New();
        Assert.True(second < third);
        Assert.Equal(first.Timestamp, third.Timestamp);

        // Overflow at max 80-bit random
        byte[] maxBytes = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        var overflowGen = new UlidGenerator(() => 1_700_000_000_000L, span => maxBytes.CopyTo(span));
        _ = overflowGen.New();
        Assert.Throws<OverflowException>(() => overflowGen.New());

        // Explicit timestamp is preserved even when earlier than previous wall clock
        var earlier = DateTimeOffset.FromUnixTimeMilliseconds(1_600_000_000_000L);
        var exp1 = generator.New(earlier);
        var exp2 = generator.New(earlier);
        Assert.Equal(earlier, exp1.Timestamp);
        Assert.Equal(earlier, exp2.Timestamp);
        Assert.True(exp1 < exp2);

        Assert.Throws<ArgumentOutOfRangeException>(() => generator.New(DateTimeOffset.UnixEpoch.AddMilliseconds(-1)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("01aryz6s41tsv4rrffq69g5fa")]
    [InlineData("01aryz6s41tsv4rrffq69g5fav0")]
    [InlineData("80000000000000000000000000")]
    [InlineData("01aryz6s41tsv4rrffq69g5fai")]
    [InlineData("01aryz6s41tsv4rrffq69g5fal")]
    [InlineData("01aryz6s41tsv4rrffq69g5fao")]
    [InlineData("01aryz6s41tsv4rrffq69g5fau")]
    [InlineData("01ARYZ6S41TSV4RRFFQ69G5FAI")]
    [InlineData(" 01aryz6s41tsv4rrffq69g5fa")]
    [InlineData("01aryz6s41tsv4rrffq69g5fa ")]
    [InlineData("01aryz6s41tsv4rrffq69g5f\u00e9")]
    public void RejectsInvalidStringsAndJsonInputs(string? invalid)
    {
        Assert.False(Ulid.TryParse(invalid, out _));
        Assert.False(Str.IsUlid(invalid));
        if (invalid is not null)
        {
            Assert.False(Ulid.TryParse(invalid.AsSpan(), out _));
            Assert.Throws<FormatException>(() => Ulid.Parse(invalid, CultureInfo.InvariantCulture));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Ulid>(JsonSerializer.Serialize(invalid)));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<Ulid, int>>($"{{{JsonSerializer.Serialize(invalid)}:1}}"));
        }
        else
        {
            Assert.Throws<ArgumentNullException>(() => Ulid.Parse(invalid!, CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void RejectsUnsupportedFormatsAndNonStringJsonTokens()
    {
        var id = Ulid.New();
        Assert.Throws<FormatException>(() => id.ToString("l", CultureInfo.InvariantCulture));
        Assert.Throws<FormatException>(() => id.ToString("u", CultureInfo.InvariantCulture));
        Assert.Throws<FormatException>(() => id.ToString("D", CultureInfo.InvariantCulture));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Ulid>("12345"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Ulid>("true"));
    }

    [Fact]
    public void UlidIdAndClockFactoriesWork()
    {
        var clock = new Clock();
        var instant = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        clock.Freeze(instant);

        var first = clock.NewUlid();
        var second = clock.NewUlid();
        Assert.Equal(instant, first.Timestamp);
        Assert.Equal(instant, second.Timestamp);
        Assert.True(first < second);

        var id1 = clock.NewUlidId<Tag>();
        var id2 = UlidId<Tag>.New(instant.AddSeconds(1));
        Assert.Equal(instant, id1.Timestamp);
        Assert.Equal(id1.Value.ToString(), id1.ToString());
        Assert.Equal(id1, UlidId<Tag>.Parse(id1.ToString(), CultureInfo.InvariantCulture));
        Assert.Equal(id1, UlidId<Tag>.Parse(id1.Value.ToString("U", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
        Assert.True(UlidId<Tag>.TryParse(id1.ToString(), null, out var parsed));
        Assert.Equal(id1, parsed);
        Assert.False(UlidId<Tag>.TryParse("bad", null, out _));
        Assert.Throws<FormatException>(() => UlidId<Tag>.Parse("bad", CultureInfo.InvariantCulture));
        Assert.True(id1 < id2 && id1 <= id2 && id2 > id1 && id2 >= id1);

        clock.Resume();
        var live = clock.NewUlid();
        Assert.True(live.Timestamp > DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void FrozenClocksKeepIndependentMonotonicStateAndDistinctIds()
    {
        var t1 = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(10);
        var clockA = new Clock();
        var clockB = new Clock();
        clockA.Freeze(t1);
        clockB.Freeze(t2);

        var prevA = clockA.NewUlid();
        var prevB = clockB.NewUlid();
        for (var i = 0; i < 32; i++)
        {
            var nextA = clockA.NewUlid();
            var nextB = clockB.NewUlid();
            Assert.True(prevA < nextA);
            Assert.True(prevB < nextB);
            prevA = nextA;
            prevB = nextB;
        }

        var same1 = new Clock();
        var same2 = new Clock();
        same1.Freeze(t1);
        same2.Freeze(t1);
        var seen = new HashSet<Ulid>();
        for (var i = 0; i < 32; i++)
        {
            Assert.True(seen.Add(same1.NewUlid()));
            Assert.True(seen.Add(same2.NewUlid()));
        }

        // Nested FreezeScope restores outer monotonic state when disposed
        var nested = new Clock();
        nested.Freeze(t1);
        var outer = nested.NewUlid();
        for (var i = 0; i < 32; i++)
        {
            using (nested.FreezeScope(t2))
                _ = nested.NewUlid();
            var next = nested.NewUlid();
            Assert.Equal(t1, next.Timestamp);
            Assert.True(outer < next);
            outer = next;
        }
    }

    [Fact]
    public void FreezeScopesAtTheSameInstantNeverRepeatAnId()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var seen = new HashSet<Ulid>();
        var outer = clock.NewUlid();
        Assert.True(seen.Add(outer));
        for (var i = 0; i < 32; i++)
        {
            using (clock.FreezeScope())
            {
                Assert.True(seen.Add(clock.NewUlid()));
                using (clock.FreezeScope())
                    Assert.True(seen.Add(clock.NewUlid()));
                Assert.True(seen.Add(clock.NewUlid()));
            }

            var next = clock.NewUlid();
            Assert.True(seen.Add(next));
            Assert.True(outer < next);
            outer = next;
        }
    }

    [Fact]
    public void TypedIdsSerializeAsPlainValuesAndHandleMaxUlid()
    {
        var ulidId = UlidId<Tag>.New();
        var maxUlidId = new UlidId<Tag>(Ulid.MaxValue);
        var entityId = EntityId<Tag>.New();
        var legacyId = new LegacyId<Tag>(42);

        Assert.Equal($"\"{ulidId}\"", JsonSerializer.Serialize(ulidId));
        Assert.Equal(ulidId, JsonSerializer.Deserialize<UlidId<Tag>>($"\"{ulidId.Value.ToString("U", CultureInfo.InvariantCulture)}\""));
        Assert.Equal($"\"{Ulid.MaxValue}\"", JsonSerializer.Serialize(maxUlidId));
        Assert.Equal(maxUlidId, JsonSerializer.Deserialize<UlidId<Tag>>($"\"{Ulid.MaxValue}\""));

        Assert.Equal($"\"{entityId}\"", JsonSerializer.Serialize(entityId));
        Assert.Equal(entityId, JsonSerializer.Deserialize<EntityId<Tag>>($"\"{entityId}\""));

        Assert.Equal("42", JsonSerializer.Serialize(legacyId));
        Assert.Equal(legacyId, JsonSerializer.Deserialize<LegacyId<Tag>>("42"));

        var envelope = new TypedIdEnvelope(
            maxUlidId,
            entityId,
            legacyId,
            new Dictionary<UlidId<Tag>, string> { [ulidId] = "u" },
            new Dictionary<EntityId<Tag>, string> { [entityId] = "e" });
        var aotJson = JsonSerializer.Serialize(envelope, UlidJsonContext.Default.TypedIdEnvelope);
        Assert.Contains($"\"{Ulid.MaxValue}\"", aotJson, StringComparison.Ordinal);
        Assert.Contains($"\"{ulidId}\":\"u\"", aotJson, StringComparison.Ordinal);
        Assert.Contains($"\"{entityId}\":\"e\"", aotJson, StringComparison.Ordinal);

        var restored = JsonSerializer.Deserialize(aotJson, UlidJsonContext.Default.TypedIdEnvelope)!;
        Assert.Equal(maxUlidId, restored.UlidId);
        Assert.Equal(entityId, restored.EntityId);
        Assert.Equal(legacyId, restored.LegacyId);
        Assert.Equal("u", restored.ByUlid[ulidId]);
        Assert.Equal("e", restored.ByEntity[entityId]);
    }
}
