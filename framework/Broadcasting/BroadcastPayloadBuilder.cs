using System.Reflection;
using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Builds broadcast event names and JSON-safe payloads from <see cref="IShouldBroadcast"/> instances.</summary>
public static class BroadcastPayloadBuilder
{
    internal static readonly JsonSerializerOptions JsonOptions = JsonSerializer.IsReflectionEnabledByDefault
        ? new(JsonSerializerDefaults.Web)
        : new(JsonSerializerDefaults.Web) { TypeInfoResolver = BroadcastJsonContext.Default };

    /// <summary>Validates that a broadcast event name is non-empty and does not use the reserved <c>larasharp:</c> prefix.</summary>
    public static void ValidateEventName(string eventName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (eventName.StartsWith("larasharp:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Broadcast event name [{eventName}] uses the reserved 'larasharp:' prefix.", nameof(eventName));
    }

    /// <summary>Resolves the wire event name from <see cref="IShouldBroadcast.BroadcastAs"/> or the concrete type name.</summary>
    public static string ResolveEventName(IShouldBroadcast broadcastEvent)
    {
        ArgumentNullException.ThrowIfNull(broadcastEvent);
        var custom = broadcastEvent.BroadcastAs();
        return string.IsNullOrWhiteSpace(custom) ? broadcastEvent.GetType().Name : custom;
    }

    /// <summary>Builds the broadcast payload dictionary from <see cref="IShouldBroadcast.BroadcastWith"/> or public properties.</summary>
    public static IReadOnlyDictionary<string, object?> BuildPayload(IShouldBroadcast broadcastEvent)
    {
        ArgumentNullException.ThrowIfNull(broadcastEvent);
        if (broadcastEvent.BroadcastWith() is { } explicitPayload)
            return new Dictionary<string, object?>(explicitPayload, StringComparer.Ordinal);

        var properties = broadcastEvent.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var payload = new Dictionary<string, object?>(properties.Length, StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
                continue;
            payload[property.Name] = property.GetValue(broadcastEvent);
        }
        return payload;
    }

    /// <summary>Builds a normalized broadcast envelope when <see cref="IShouldBroadcast.BroadcastWhen"/> is true and channels are non-empty.</summary>
    internal static bool TryBuildEnvelope(
        IShouldBroadcast broadcastEvent,
        Func<string?> currentSocketId,
        string? explicitSocketId,
        out BroadcastEnvelope envelope)
    {
        if (!broadcastEvent.BroadcastWhen())
        {
            envelope = null!;
            return false;
        }

        var targets = broadcastEvent.BroadcastOn();
        if (targets is null || targets.Count == 0)
        {
            envelope = null!;
            return false;
        }

        var channelNames = targets.Select(static channel => channel.Name).ToArray();
        var eventName = ResolveEventName(broadcastEvent);
        ValidateEventName(eventName);
        var payload = BuildPayload(broadcastEvent);
        var socketId = explicitSocketId ?? (broadcastEvent.DontBroadcastToCurrentUser() ? currentSocketId() : null);
        envelope = new BroadcastEnvelope(channelNames, eventName, payload, socketId, broadcastEvent.BroadcastConnection());
        return true;
    }

    /// <summary>Serializes a broadcast payload dictionary into JSON text.</summary>
    public static string SerializePayload(IReadOnlyDictionary<string, object?> payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    /// <summary>Deserializes a JSON object string into a dictionary with normalized primitive CLR values.</summary>
    public static IReadOnlyDictionary<string, object?> DeserializePayload(string payloadJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);
        using var document = JsonDocument.Parse(payloadJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Broadcast payload JSON must be an object.");
        return ReadObject(document.RootElement);
    }

    private static Dictionary<string, object?> ReadObject(JsonElement element)
    {
        var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            dictionary[property.Name] = Unwrap(property.Value);
        return dictionary;
    }

    private static object? Unwrap(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var integer) ? (object)integer : element.GetDouble(),
        JsonValueKind.Array => element.EnumerateArray().Select(Unwrap).ToArray(),
        JsonValueKind.Object => ReadObject(element),
        _ => element.GetRawText(),
    };
}
