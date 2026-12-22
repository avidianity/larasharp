using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Context;

/// <summary>JSON-serializable snapshot of visible and hidden execution context.</summary>
public sealed record ContextSnapshot
{
    /// <summary>Gets an empty context snapshot.</summary>
    public static ContextSnapshot Empty { get; } = new();

    /// <summary>Gets the serialized visible context entries.</summary>
    public IReadOnlyDictionary<string, JsonElement> Data { get; init; } =
        new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>Gets the serialized hidden context entries.</summary>
    public IReadOnlyDictionary<string, JsonElement> Hidden { get; init; } =
        new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>Gets a value indicating whether both visible and hidden dictionaries are empty.</summary>
    [JsonIgnore]
    public bool IsEmpty => Data.Count == 0 && Hidden.Count == 0;
}
