using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Configuration;

/// <summary>Serializes and deserializes <see cref="MaintenancePayload"/> JSON consistently across drivers.</summary>
public static class MaintenancePayloadCodec
{
    public static byte[] SerializeToUtf8Bytes(MaintenancePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            WritePayload(writer, payload);
        return buffer.WrittenSpan.ToArray();
    }

    public static string Serialize(MaintenancePayload payload) =>
        Encoding.UTF8.GetString(SerializeToUtf8Bytes(payload));

    public static MaintenancePayload Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Deserialize(Encoding.UTF8.GetBytes(json));
    }

    public static MaintenancePayload Deserialize(ReadOnlyMemory<byte> utf8Json)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new MaintenancePayload();

            var status = ReadStatus(root);
            var retry = ReadRetry(root);
            var secret = ReadOptionalString(root, "secret");
            var message = ReadOptionalString(root, "message");
            var except = ReadExcept(root);
            DateTimeOffset? activatedAt = root.TryGetProperty("activated_at", out var atElement) && atElement.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(atElement.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed : null;
            return new(status, retry, secret, except, message, activatedAt);
        }
        catch (JsonException)
        {
            return new MaintenancePayload();
        }
    }

    private static void WritePayload(Utf8JsonWriter writer, MaintenancePayload payload)
    {
        writer.WriteStartObject();
        writer.WriteNumber("status", payload.Status);
        if (payload.RetryAfterSeconds is { } retry)
            writer.WriteNumber("retry", retry);
        if (!string.IsNullOrEmpty(payload.Secret))
            writer.WriteString("secret", payload.Secret);
        if (!string.IsNullOrEmpty(payload.Message))
            writer.WriteString("message", payload.Message);
        if (payload.Except is { Count: > 0 } except)
        {
            writer.WriteStartArray("except");
            foreach (var entry in except)
                writer.WriteStringValue(entry);
            writer.WriteEndArray();
        }
        writer.WriteString("activated_at", (payload.ActivatedAt ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture));
        writer.WriteEndObject();
    }

    private static int ReadStatus(JsonElement root) =>
        root.TryGetProperty("status", out var element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt32(out var parsed)
        && parsed is >= 400 and <= 599
            ? parsed
            : StatusCodes.Status503ServiceUnavailable;

    private static int? ReadRetry(JsonElement root) =>
        root.TryGetProperty("retry", out var element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt32(out var parsed)
        && parsed > 0
            ? parsed
            : null;

    private static string? ReadOptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static List<string>? ReadExcept(JsonElement root)
    {
        if (!root.TryGetProperty("except", out var element) || element.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } value)
                list.Add(value);
        }
        return list;
    }
}
