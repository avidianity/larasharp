using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Configuration;

/// <summary>File-backed maintenance mode store under <c>storage/framework/down</c>.</summary>
public sealed class FileMaintenanceMode : IMaintenanceMode, ISingleServerOnly
{
    private readonly string filePath;

    public FileMaintenanceMode(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        filePath = Path.Combine(root, "storage", "framework", "down");
    }

    public string SingleServerReason => "FileMaintenanceMode stores maintenance mode state on one machine's local filesystem.";
    public string SingleServerFix => "Set MAINTENANCE_DRIVER=cache with a shared cache store, or register a shared IMaintenanceMode.";

    public bool IsActive => File.Exists(filePath);

    public MaintenancePayload? Current()
    {
        if (!File.Exists(filePath))
            return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(filePath));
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
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (JsonException)
        {
            return new MaintenancePayload();
        }
    }

    public void Activate(MaintenancePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        payload.Validate();
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            WritePayload(writer, payload);
        FileProtection.WriteBytesOwnerOnly(filePath, buffer.WrittenSpan, overwrite: true, checkExisting: false);
    }

    public void Deactivate()
    {
        if (File.Exists(filePath))
            File.Delete(filePath);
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
