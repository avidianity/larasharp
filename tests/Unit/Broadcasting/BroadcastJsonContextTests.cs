using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Proves that applications without reflection-based JSON send the same payload text as every other application.</summary>
public sealed class BroadcastJsonContextTests
{
    private static readonly JsonSerializerOptions Generated = new(JsonSerializerDefaults.Web) { TypeInfoResolver = BroadcastJsonContext.Default };

    [Fact]
    public void GeneratedMetadataWritesTheSameTextAsReflection()
    {
        IReadOnlyDictionary<string, object?> payload = new Dictionary<string, object?>
        {
            ["Text"] = "Ann + <Bob> é",
            ["none"] = null,
            ["numbers"] = new object[] { 1, 2L, 1.5f, 2.25d, 3.10m, true },
            ["list"] = new List<object?> { "a", null },
            ["names"] = new List<string> { "a", "b" },
            ["tags"] = new[] { "x", "y" },
            ["id"] = Guid.Parse("0b8f6c1e-6f1d-4f0e-9a53-2f4f0c1f7a11"),
            ["day"] = new DateOnly(2026, 12, 25),
            ["at"] = new DateTime(2026, 12, 25, 1, 2, 3, DateTimeKind.Utc),
            ["offset"] = new DateTimeOffset(2026, 12, 25, 1, 2, 3, TimeSpan.FromHours(8)),
            ["element"] = JsonElement.Parse("""{"b":[1,2]}"""),
            ["nested"] = new Dictionary<string, object?> { ["Key"] = 1 },
        };

        Assert.Equal(BroadcastPayloadBuilder.SerializePayload(payload), JsonSerializer.Serialize(payload, Generated));
    }

    [Fact]
    public void GeneratedMetadataRefusesUnknownTypes() =>
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?> { ["when"] = new Version(1, 0) }, Generated));
}
