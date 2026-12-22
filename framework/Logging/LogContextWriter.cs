using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Support;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Larasharp.Framework.Logging;

internal static class LogContextWriter
{
    private static readonly string[] SensitiveKeys =
    [
        "body", "webhook", "api_key", "api-key", "apikey", "password", "secret",
        "token", "authorization", "cookie", "credential", "private_key", "passphrase",
    ];

    internal static bool IsSensitive(string key) =>
        SensitiveKeys.Any(term => key.Contains(term, StringComparison.OrdinalIgnoreCase));

    internal static string ValidateKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return key;
    }

    internal static string Sanitize(string key, object value) => value switch
    {
        Secret => "***",
        string text when !IsSensitive(key) => text,
        _ => "***",
    };

    internal static void Write(
        Utf8JsonWriter writer,
        IContextRepository? executionContext,
        ConcurrentDictionary<string, string> local,
        IEnumerable<KeyValuePair<string, object>>? callContext)
    {
        var ambient = executionContext is { } repo && !repo.IsEmpty() ? repo.All() : null;
        if (ambient is null && callContext is null)
        {
            WriteStringDictionary(writer, local);
            return;
        }

        var explicitEntries = BuildExplicitEntries(local, callContext);
        writer.WriteStartObject("Context");
        if (ambient is not null)
            WriteAmbientEntries(writer, ambient, explicitEntries);
        foreach (var pair in explicitEntries)
            writer.WriteString(pair.Key, pair.Value);
        writer.WriteEndObject();
    }

    private static Dictionary<string, string> BuildExplicitEntries(
        ConcurrentDictionary<string, string> local,
        IEnumerable<KeyValuePair<string, object>>? callContext)
    {
        var merged = new Dictionary<string, string>(local, StringComparer.Ordinal);
        if (callContext is null)
            return merged;
        foreach (var pair in callContext)
            merged[ValidateKey(pair.Key)] = Sanitize(pair.Key, pair.Value);
        return merged;
    }

    private static void WriteAmbientEntries(
        Utf8JsonWriter writer,
        IReadOnlyDictionary<string, object?> ambient,
        Dictionary<string, string> explicitEntries)
    {
        foreach (var pair in ambient)
        {
            if (explicitEntries.ContainsKey(pair.Key))
                continue;
            writer.WritePropertyName(pair.Key);
            WriteAmbientValue(writer, pair.Key, pair.Value);
        }
    }

    private static void WriteStringDictionary(Utf8JsonWriter writer, ConcurrentDictionary<string, string> values)
    {
        writer.WriteStartObject("Context");
        foreach (var pair in values)
            writer.WriteString(pair.Key, pair.Value);
        writer.WriteEndObject();
    }

    private static void WriteAmbientValue(Utf8JsonWriter writer, string key, object? value)
    {
        if (IsSensitive(key) || value is Secret)
        {
            writer.WriteStringValue("***");
            return;
        }
        WriteValue(writer, value);
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }
        if (value is Secret)
        {
            writer.WriteStringValue("***");
            return;
        }
        if (value is IReadOnlyDictionary<string, object?> map)
        {
            WriteObject(writer, map);
            return;
        }
        if (value is IReadOnlyList<object?> list)
        {
            WriteArray(writer, list);
            return;
        }
        JsonSerializer.Serialize(writer, value, value.GetType());
    }

    private static void WriteObject(Utf8JsonWriter writer, IReadOnlyDictionary<string, object?> map)
    {
        writer.WriteStartObject();
        foreach (var entry in map)
        {
            writer.WritePropertyName(entry.Key);
            WriteAmbientValue(writer, entry.Key, entry.Value);
        }
        writer.WriteEndObject();
    }

    private static void WriteArray(Utf8JsonWriter writer, IReadOnlyList<object?> list)
    {
        writer.WriteStartArray();
        foreach (var item in list)
            WriteValue(writer, item);
        writer.WriteEndArray();
    }
}
