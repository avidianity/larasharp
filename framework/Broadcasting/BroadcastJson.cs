using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Reads and writes all broadcasting JSON, with generated metadata when reflection-based JSON is off.</summary>
internal static class BroadcastJson
{
    private static readonly JsonSerializerOptions Options = JsonSerializer.IsReflectionEnabledByDefault
        ? ReflectionOptions()
        : BroadcastJsonContext.Default.Options;

    internal static JsonTypeInfo<T> TypeInfo<T>() => Options.GetTypeInfo<T>();

    internal static string Serialize<T>(T value) => JsonSerializer.Serialize(value, TypeInfo<T>());

    internal static T? Deserialize<T>(string json) => JsonSerializer.Deserialize(json, TypeInfo<T>());

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Runs only when the application itself turned reflection-based JSON on.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Runs only when the application itself turned reflection-based JSON on.")]
    private static JsonSerializerOptions ReflectionOptions() => JsonSerializerOptions.Web;
}
