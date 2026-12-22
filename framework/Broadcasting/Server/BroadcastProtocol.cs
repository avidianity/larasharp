using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Broadcasting.Server;

internal static class BroadcastProtocol
{
    private static readonly JsonSerializerOptions JsonOptions = BroadcastPayloadBuilder.JsonOptions;

    internal static string ConnectionEstablished(string socketId, int activityTimeoutSeconds)
    {
        var inner = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["socket_id"] = socketId,
            ["activity_timeout"] = activityTimeoutSeconds,
        }, JsonOptions);
        return Envelope("pusher:connection_established", inner);
    }

    internal static string Pong() => Envelope("pusher:pong", "{}");

    internal static string Error(string message, int code)
    {
        var inner = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["message"] = message,
            ["code"] = code,
        }, JsonOptions);
        return Envelope("pusher:error", inner);
    }

    internal static string SubscriptionSucceeded(string channel, IReadOnlyDictionary<string, PresenceMember>? members = null)
    {
        if (members is null)
            return Envelope("pusher_internal:subscription_succeeded", "{}", channel);

        var hash = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var member in members.Values)
            hash[member.UserId] = member.UserInfo;

        var ids = hash.Keys.ToArray();
        var inner = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["presence"] = new Dictionary<string, object?>
            {
                ["count"] = ids.Length,
                ["ids"] = ids,
                ["hash"] = hash,
            },
        }, JsonOptions);
        return Envelope("pusher_internal:subscription_succeeded", inner, channel);
    }

    internal static string MemberAdded(string channel, PresenceMember member)
    {
        var inner = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["user_id"] = member.UserId,
            ["user_info"] = member.UserInfo,
        }, JsonOptions);
        return Envelope("pusher_internal:member_added", inner, channel);
    }

    internal static string MemberRemoved(string channel, string userId)
    {
        var inner = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["user_id"] = userId,
        }, JsonOptions);
        return Envelope("pusher_internal:member_removed", inner, channel);
    }

    internal static string ChannelEvent(string channel, string eventName, string dataJson) =>
        Envelope(eventName, dataJson, channel);

    internal static bool TryParseFrame(
        string json,
        out string eventName,
        out string? channel,
        out JsonElement dataElement,
        out string rawData)
    {
        eventName = "";
        channel = null;
        dataElement = default;
        rawData = "{}";

        if (!TryParseObject(json, out var root))
            return false;
        if (!TryGetNonEmptyString(root, "event", out eventName))
            return false;

        channel = GetOptionalString(root, "channel");
        if (root.TryGetProperty("data", out var data))
        {
            dataElement = data;
            rawData = ExtractStringOrRaw(data);
        }
        return true;
    }

    internal static bool TryParseSubscribe(
        JsonElement data,
        out string channel,
        out string? auth,
        out string? channelData)
    {
        channel = "";
        auth = null;
        channelData = null;

        if (!TryUnwrapObject(data, out var obj))
            return false;
        if (!TryGetNonEmptyString(obj, "channel", out channel))
            return false;

        auth = GetOptionalString(obj, "auth");
        channelData = obj.TryGetProperty("channel_data", out var cdProp) ? ExtractStringOrRaw(cdProp) : null;
        return true;
    }

    private static bool TryParseObject(string json, out JsonElement root)
    {
        root = default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            root = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryUnwrapObject(JsonElement data, out JsonElement obj)
    {
        if (data.ValueKind == JsonValueKind.Object)
        {
            obj = data;
            return true;
        }
        if (data.ValueKind == JsonValueKind.String)
            return TryParseObject(data.GetString() ?? "", out obj);
        obj = default;
        return false;
    }

    private static bool TryGetNonEmptyString(JsonElement obj, string property, out string value)
    {
        value = GetOptionalString(obj, property) ?? "";
        return !string.IsNullOrWhiteSpace(value);
    }

    private static string? GetOptionalString(JsonElement obj, string property) =>
        obj.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static string ExtractStringOrRaw(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() ?? "{}" : element.GetRawText();

    internal static bool TryParsePresenceMember(string? channelDataJson, out PresenceMember member)
    {
        member = null!;
        if (string.IsNullOrWhiteSpace(channelDataJson))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(channelDataJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            if (!doc.RootElement.TryGetProperty("user_id", out var idProp))
                return false;
            var userId = idProp.ValueKind switch
            {
                JsonValueKind.String => idProp.GetString(),
                JsonValueKind.Number => idProp.GetRawText(),
                _ => Convert.ToString(idProp.ToString(), CultureInfo.InvariantCulture),
            };
            if (string.IsNullOrWhiteSpace(userId))
                return false;

            JsonElement userInfo;
            if (doc.RootElement.TryGetProperty("user_info", out var infoProp))
            {
                userInfo = infoProp.Clone();
            }
            else
            {
                using var empty = JsonDocument.Parse("{}");
                userInfo = empty.RootElement.Clone();
            }
            member = new PresenceMember(userId, userInfo);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Envelope(string eventName, string dataJson, string? channel = null)
    {
        var frame = new Dictionary<string, object?>(3, StringComparer.Ordinal)
        {
            ["event"] = eventName,
            ["data"] = dataJson,
        };
        if (channel is not null)
            frame["channel"] = channel;
        return JsonSerializer.Serialize(frame, JsonOptions);
    }
}
