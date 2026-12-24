using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;

namespace Larasharp.Framework.Broadcasting.Server;

internal static class BroadcastProtocol
{
    private const int MinSupportedProtocol = 5;
    private const int MaxSupportedProtocol = 7;

    internal const WebSocketCloseStatus CloseUnknownAppKey = (WebSocketCloseStatus)4001;
    internal const WebSocketCloseStatus CloseUnsupportedProtocol = (WebSocketCloseStatus)4007;
    /// <summary>pusher-js does not connect again after a code from 4000 to 4099.</summary>
    internal const WebSocketCloseStatus CloseScopeEnded = (WebSocketCloseStatus)4003;
    /// <summary>pusher-js connects again after one second after a code from 4100 to 4199.</summary>
    internal const WebSocketCloseStatus CloseScopeSuspended = (WebSocketCloseStatus)4101;
    internal const WebSocketCloseStatus CloseOutboundQueueOverflow = (WebSocketCloseStatus)4100;
    internal const WebSocketCloseStatus CloseSnapshotFailed = (WebSocketCloseStatus)4100;
    internal const WebSocketCloseStatus CloseServerShutdown = (WebSocketCloseStatus)4200;
    internal const WebSocketCloseStatus ClosePongTimeout = (WebSocketCloseStatus)4201;
    internal const WebSocketCloseStatus ClosePayloadTooLarge = (WebSocketCloseStatus)4301;

    private static readonly JsonSerializerOptions JsonOptions = BroadcastPayloadBuilder.JsonOptions;

    internal static bool IsSupportedProtocolVersion(string? protocol)
    {
        if (string.IsNullOrWhiteSpace(protocol))
            return true;
        return int.TryParse(protocol, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            && version is >= MinSupportedProtocol and <= MaxSupportedProtocol;
    }

    internal static string ConnectionEstablished(string socketId, int activityTimeoutSeconds)
    {
        var inner = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["socket_id"] = socketId,
            ["activity_timeout"] = activityTimeoutSeconds,
        }, JsonOptions);
        return Envelope("pusher:connection_established", inner);
    }

    internal static string Ping() => Envelope("pusher:ping", "{}");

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

    internal static string SubscriptionError(string channel, string message, int code)
    {
        var isAuthError = code == 4009;
        var inner = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = isAuthError ? "AuthError" : "SubscriptionError",
            ["error"] = message,
            ["status"] = isAuthError ? 403 : 400,
            ["code"] = code,
        }, JsonOptions);
        return Envelope("pusher:subscription_error", inner, channel);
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

    internal static string MemberAddedData(PresenceMember member) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["user_id"] = member.UserId,
            ["user_info"] = member.UserInfo,
        }, JsonOptions);

    internal static string MemberRemovedData(string userId) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["user_id"] = userId,
        }, JsonOptions);

    internal static string ChannelEvent(string channel, string eventName, string dataJson, string? userId = null) =>
        Envelope(eventName, dataJson, channel, userId);

    internal static int MeasureSubscribeFrameBytes(string channelName, string? auth, string? channelData) =>
        // Exact UTF-8 byte length of JSON.stringify({ event: "pusher:subscribe", data: { auth, channel_data, channel } }).
        // Fixed wrapper {"event":"pusher:subscribe","data":{"auth":,"channel_data":,"channel":}} is 72 bytes.
        72
        + MeasureJsonStringUtf8Bytes(auth)
        + MeasureJsonStringUtf8Bytes(channelData)
        + MeasureJsonStringUtf8Bytes(channelName);

    private static int MeasureJsonStringUtf8Bytes(string? value)
    {
        if (value is null)
            return 4;

        var bytes = 2;
        for (var i = 0; i < value.Length; i++)
            bytes += MeasureJsonCharUtf8Bytes(value, ref i);
        return bytes;
    }

    private const string TwoByteJsonEscapes = "\"\\\b\f\n\r\t";

    private static int MeasureJsonCharUtf8Bytes(string value, ref int index)
    {
        var ch = value[index];
        if (TwoByteJsonEscapes.Contains(ch, StringComparison.Ordinal))
            return 2;
        if (ch < 0x20)
            return 6;
        if (char.IsSurrogate(ch))
        {
            if (char.IsHighSurrogate(ch) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                index++;
                return 4;
            }
            return 6;
        }
        return ch <= 0x7F ? 1 : ch <= 0x7FF ? 2 : 3;
    }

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
        if (string.IsNullOrWhiteSpace(channelDataJson) || !TryParseObject(channelDataJson, out var root)
            || !TryExtractUserId(root, out var userId))
        {
            return false;
        }
        JsonElement userInfo;
        if (root.TryGetProperty("user_info", out var infoProp))
            userInfo = infoProp.Clone();
        else
        {
            using var empty = JsonDocument.Parse("{}");
            userInfo = empty.RootElement.Clone();
        }
        if (HasLoneSurrogate(userId))
            return false;
        var candidate = new PresenceMember(userId, userInfo);
        try
        {
            _ = SubscriptionSucceeded("presence-member", new Dictionary<string, PresenceMember>(StringComparer.Ordinal) { [userId] = candidate });
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
        member = candidate;
        return true;
    }

    private static bool HasLoneSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (!char.IsSurrogate(value[i]))
                continue;
            if (!char.IsHighSurrogate(value[i]) || i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                return true;
            i++;
        }
        return false;
    }

    private static bool TryExtractUserId(JsonElement root, out string userId)
    {
        userId = "";
        if (!root.TryGetProperty("user_id", out var idProp))
            return false;
        string? parsed;
        try
        {
            parsed = idProp.ValueKind switch
            {
                JsonValueKind.String => idProp.GetString(),
                JsonValueKind.Number => idProp.GetRawText(),
                _ => Convert.ToString(idProp.ToString(), CultureInfo.InvariantCulture),
            };
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(parsed))
            return false;
        userId = parsed;
        return true;
    }

    private static string Envelope(string eventName, string dataJson, string? channel = null, string? userId = null)
    {
        var frame = new Dictionary<string, object?>(4, StringComparer.Ordinal)
        {
            ["event"] = eventName,
            ["data"] = dataJson,
        };
        if (channel is not null)
            frame["channel"] = channel;
        if (userId is not null)
            frame["user_id"] = userId;
        return JsonSerializer.Serialize(frame, JsonOptions);
    }
}
