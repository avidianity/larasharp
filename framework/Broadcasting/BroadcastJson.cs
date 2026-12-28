using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Reads and writes all broadcasting JSON, with generated metadata when reflection-based JSON is off.</summary>
public static class BroadcastJson
{
    private const string ReflectionReason =
        "Runs only when the application itself turned reflection-based JSON on. "
        + "Types nested in a payload are then not protected from trimming, so their properties can be missing, as the guide says.";

    private static readonly JsonSerializerOptions Options = JsonSerializer.IsReflectionEnabledByDefault
        ? ReflectionOptions()
        : BroadcastJsonContext.Default.Options;

    internal static JsonTypeInfo<T> TypeInfo<T>() => Options.GetTypeInfo<T>();

    /// <summary>Writes a message using the broadcast format.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, TypeInfo<T>());

    /// <summary>Reads a message from the broadcast format.</summary>
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize(json, TypeInfo<T>());

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = ReflectionReason)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = ReflectionReason)]
    private static JsonSerializerOptions ReflectionOptions() => JsonSerializerOptions.Web;
}
