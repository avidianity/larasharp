using System.Reflection;
using System.Text.Json;

namespace Larasharp.Platform.Jobs;

/// <summary>
/// Maps stored names to job, event, listener and notification types.
/// Payloads name types only through this registry, so a payload cannot load an arbitrary type.
/// </summary>
public sealed class JobRegistry
{
    private readonly Dictionary<string, Type> types = new(StringComparer.Ordinal);

    /// <summary>Gets every registered type.</summary>
    public IEnumerable<Type> Types => types.Values;

    /// <summary>Registers every concrete job, listener, event and notification type in the assemblies.</summary>
    /// <param name="assemblies">The assemblies to scan.</param>
    /// <returns>The registry with the discovered types.</returns>
    public static JobRegistry Discover(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var registry = new JobRegistry();
        registry.Add(typeof(QueuedListenerJob), typeof(SendNotificationJob));
        foreach (var type in assemblies.SelectMany(assembly => assembly.GetTypes()).Where(Concrete))
            registry.AddDiscovered(type);
        return registry;
    }

    /// <summary>Registers types explicitly.</summary>
    /// <param name="registered">The types to add.</param>
    /// <returns>This registry.</returns>
    public JobRegistry Add(params Type[] registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        foreach (var type in registered)
            types[NameOf(type)] = type;
        return this;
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
        types.TryGetValue(name, out var type) ? type : throw new KeyNotFoundException($"Unregistered job type: {name}");

    internal static string Serialize(object value) => JsonSerializer.Serialize(value, value.GetType(), PayloadJson.Options);

    internal object Deserialize(string name, string json) =>
        JsonSerializer.Deserialize(json, Resolve(name), PayloadJson.Options)
            ?? throw new JsonException($"Empty data for {name}.");

    private void AddDiscovered(Type type)
    {
        if (typeof(Job).IsAssignableFrom(type) || typeof(Notification).IsAssignableFrom(type))
            Add(type);
        foreach (var handled in ListenerTypes.EventsOf(type))
            Add(type, handled);
    }

    private static bool Concrete(Type type) => type is { IsAbstract: false, IsGenericTypeDefinition: false, IsClass: true };
}
