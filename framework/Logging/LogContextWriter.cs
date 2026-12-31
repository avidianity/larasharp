using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Support;
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Logging;

internal static class LogContextWriter
{
    private const string Redacted = "***";

    internal static readonly JsonSerializerOptions SerializerOptions = new() { Converters = { new RedactingSecretConverter() } };

    private static readonly string[] SensitiveKeys =
    [
        "body", "webhook", "api_key", "api-key", "apikey", "password", "secret",
        "token", "authorization", "cookie", "credential", "private_key", "private-key", "privatekey", "passphrase",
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
        Secret => Redacted,
        string text when !IsSensitive(key) => text,
        _ => Redacted,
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
            writer.WriteStringValue(Redacted);
            return;
        }
        WriteValue(writer, value);
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case Secret:
                writer.WriteStringValue(Redacted);
                return;
            case string text:
                writer.WriteStringValue(text);
                return;
            case JsonElement element:
                WriteJsonElement(writer, element);
                return;
            case IDictionary map:
                WriteObject(writer, map);
                return;
            case IEnumerable items when value is not byte[] and not JsonNode:
                WriteSequence(writer, items);
                return;
            default:
                WriteJsonElement(writer, ToElement(value));
                return;
        }
    }

    private static void WriteObject(Utf8JsonWriter writer, IDictionary map)
    {
        writer.WriteStartObject();
        foreach (DictionaryEntry entry in map)
        {
            var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty;
            writer.WritePropertyName(key);
            WriteAmbientValue(writer, key, entry.Value);
        }
        writer.WriteEndObject();
    }

    private static void WriteSequence(Utf8JsonWriter writer, IEnumerable items)
    {
        var list = items.Cast<object?>().ToList();
        if (list.Count > 0 && list.TrueForAll(IsKeyValuePair))
        {
            WritePairs(writer, list);
            return;
        }
        writer.WriteStartArray();
        foreach (var item in list)
            WriteValue(writer, item);
        writer.WriteEndArray();
    }

    private static bool IsKeyValuePair(object? item) =>
        item?.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);

    private static void WritePairs(Utf8JsonWriter writer, List<object?> pairs)
    {
        writer.WriteStartObject();
        foreach (var pair in pairs)
        {
            var element = ToElement(pair!);
            var key = element.GetProperty("Key");
            var name = key.ValueKind == JsonValueKind.String ? key.GetString()! : key.GetRawText();
            writer.WritePropertyName(name);
            WriteRedactedElement(writer, name, element.GetProperty("Value"));
        }
        writer.WriteEndObject();
    }

    private static JsonElement ToElement(object value) =>
        JsonSerializer.SerializeToElement(value, value.GetType(), SerializerOptions);

    private static void WriteRedactedElement(Utf8JsonWriter writer, string key, JsonElement element)
    {
        if (IsSensitive(key))
        {
            writer.WriteStringValue(Redacted);
            return;
        }
        WriteJsonElement(writer, element);
    }

    private static void WriteJsonElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    WriteRedactedElement(writer, property.Name, property.Value);
                }
                writer.WriteEndObject();
                return;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteJsonElement(writer, item);
                writer.WriteEndArray();
                return;
            case JsonValueKind.Undefined:
                writer.WriteNullValue();
                return;
            default:
                element.WriteTo(writer);
                return;
        }
    }

    private sealed class RedactingSecretConverter : JsonConverter<Secret>
    {
        public override Secret Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("Secret values cannot be deserialized from log context.");

        public override void Write(Utf8JsonWriter writer, Secret value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Redacted);
    }
}
