using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Proves that applications without reflection-based JSON send the same payload text as every other application.</summary>
public sealed class BroadcastJsonContextTests
{
    private static readonly Guid Id = Guid.Parse("0b8f6c1e-6f1d-4f0e-9a53-2f4f0c1f7a11");
    private static readonly DateOnly Day = new(2026, 12, 25);
    private static readonly DateTime At = new(2026, 12, 25, 1, 2, 3, DateTimeKind.Utc);
    private static readonly DateTimeOffset Offset = new(2026, 12, 25, 1, 2, 3, TimeSpan.FromHours(8));
    private static readonly JsonElement Element = JsonElement.Parse("""{"b":[1,2]}""");

    /// <summary>One value of every type that docs/broadcasting.md lists for NativeAOT.</summary>
    public static TheoryData<string, object> SupportedValues()
    {
        var data = new TheoryData<string, object>();
        foreach (var value in new object[]
        {
            "Ann + <Bob> é", true, 'c', (byte)1, (sbyte)-1, (short)-2, (ushort)2, 3, 3u, 4L, 4UL, 1.5f, 2.25d, 3.10m,
            Id, Day, new TimeOnly(1, 2, 3), At, Offset, TimeSpan.FromMinutes(5), Element,
            new byte[] { 1, 2, 3 },
            new object[] { 1, "a", true }, new List<object?> { "a", null },
            new Dictionary<string, object?> { ["Key"] = 1 },
            new[] { new Dictionary<string, object?> { ["Key"] = 1 } }, new List<Dictionary<string, object?>> { new() { ["Key"] = "a" } },
        })
        {
            data.Add(value.GetType().ToString(), value);
        }

        AddCollections(data, "a");
        AddCollections(data, true);
        AddCollections(data, 1);
        AddCollections(data, 2L);
        AddCollections(data, 2.5d);
        AddCollections(data, 3.10m);
        AddCollections(data, Id);
        AddCollections(data, Day);
        AddCollections(data, At);
        AddCollections(data, Offset);
        AddCollections(data, Element);
        return data;
    }

    [Theory]
    [MemberData(nameof(SupportedValues), DisableDiscoveryEnumeration = true)]
    public void GeneratedMetadataWritesTheSameTextAsReflection(string type, object value)
    {
        IReadOnlyDictionary<string, object?> payload = new Dictionary<string, object?> { ["Value"] = value, ["none"] = null };

        var generated = JsonSerializer.Serialize(payload, BroadcastJsonContext.Default.IReadOnlyDictionaryStringObject);

        Assert.True(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web) == generated, $"{type}: {generated}");
        Assert.Equal(generated, BroadcastPayloadBuilder.SerializePayload(payload));
    }

    [Fact]
    public void GeneratedMetadataRefusesOtherTypesWithTheirName()
    {
        IReadOnlyDictionary<string, object?> payload = new Dictionary<string, object?> { ["when"] = new Version(1, 0) };

        var error = Assert.Throws<NotSupportedException>(() =>
            JsonSerializer.Serialize(payload, BroadcastJsonContext.Default.IReadOnlyDictionaryStringObject));

        Assert.Contains("System.Version", error.Message, StringComparison.Ordinal);
    }

    private static void AddCollections<T>(TheoryData<string, object> data, T value)
    {
        foreach (var collection in new object[] { new[] { value }, new List<T> { value }, new Dictionary<string, T> { ["Key"] = value } })
            data.Add(collection.GetType().ToString(), collection);
    }
}
