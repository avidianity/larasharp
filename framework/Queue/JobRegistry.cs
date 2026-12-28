using System.Collections.Concurrent;
using System.Text.Json;

namespace Larasharp.Framework.Queue;

/// <summary>
/// Maps stored names to job, event, listener and notification types.
/// Payloads name types only through this registry, so a payload cannot load an arbitrary type.
/// </summary>
public sealed class JobRegistry
{
    private static readonly JsonSerializerOptions JobOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private const string Root = "Larasharp.";
    private readonly ConcurrentDictionary<string, Type> aliases = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Type> types = new(StringComparer.Ordinal);
    private int version;

    /// <summary>Gets every registered type.</summary>
    public IEnumerable<Type> Types => types.Values;

    /// <summary>Gets the revision of the registered types.</summary>
    public int Version => Volatile.Read(ref version);

    /// <summary>Registers types explicitly.</summary>
    /// <param name="registered">The types to add.</param>
    /// <returns>This registry.</returns>
    public JobRegistry Add(params Type[] registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        foreach (var type in registered)
        {
            var name = NameOf(type);
            types[name] = type;
            if (LegacyName(name) is { } alias)
                aliases[alias] = type;
        }
        Interlocked.Increment(ref version);
        return this;
    }

    // Payloads written before the namespace change can outlive a deployment.
    internal static string? LegacyName(string name)
    {
        const string framework = Root + "Framework.";
        const string app = Root + "App.";
        if (name.StartsWith(framework, StringComparison.Ordinal))
            return Root + "Platform." + name[framework.Length..];
        if (name.StartsWith(app, StringComparison.Ordinal))
            return Root + "Host." + name[app.Length..];
        return null;
    }

    /// <summary>Returns the stored name of a type.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The full type name.</returns>
    public static string NameOf(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.FullName ?? type.Name;
    }

    /// <summary>Finds a registered type by its stored name.</summary>
    /// <param name="name">The stored name.</param>
    /// <returns>The type.</returns>
    public Type Resolve(string name) =>
        types.TryGetValue(name, out var type) || aliases.TryGetValue(name, out type)
            ? type
            : throw new KeyNotFoundException($"Unregistered job type: {name}");

    /// <summary>Serializes an object using the job format.</summary>
    public static string Serialize(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return JsonSerializer.Serialize(value, value.GetType(), JobOptions);
    }

    /// <summary>Reads an object of a registered type.</summary>
    public object Deserialize(string name, string json) =>
        JsonSerializer.Deserialize(json, Resolve(name), JobOptions)
            ?? throw new JsonException($"Empty data for {name}.");
}
