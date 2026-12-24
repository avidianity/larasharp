using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

internal static class BroadcastEnvironmentReader
{
    internal static BroadcastOptions Read(EnvironmentValues values)
    {
        var connection = values.OptionalString("BROADCAST_CONNECTION") ?? "null";
        if (!EnvironmentValues.ValidChannel(connection))
            throw new InvalidDataException("BROADCAST_CONNECTION");

        var environment = values.OptionalString("APP_ENV");
        var pusher = ReadPusherOrReverb(values, connection);
        var redis = ReadRedis(values, connection);
        var webSocket = ReadWebSocket(values, connection, environment, pusher);
        var encryptionMasterKey = ReadEncryptionMasterKey(values);

        return new BroadcastOptions(connection)
        {
            Pusher = pusher,
            Redis = redis,
            WebSocket = webSocket,
            EncryptionMasterKey = encryptionMasterKey,
        };
    }

    private static PusherBroadcastOptions? ReadPusherOrReverb(EnvironmentValues values, string connection)
    {
        var hasPusher = connection == "pusher"
            || values.Has("PUSHER_APP_ID") || values.Has("PUSHER_APP_KEY") || values.Has("PUSHER_APP_SECRET");
        if (hasPusher)
            return ReadPusher(values, "PUSHER_", defaultScheme: "https", defaultHost: null, defaultPort: null);

        var hasReverb = connection == "reverb"
            || values.Has("REVERB_APP_ID") || values.Has("REVERB_APP_KEY") || values.Has("REVERB_APP_SECRET");
        if (hasReverb)
            return ReadPusher(values, "REVERB_", defaultScheme: "http", defaultHost: "localhost", defaultPort: 8080);

        return null;
    }

    private static PusherBroadcastOptions ReadPusher(
        EnvironmentValues values,
        string prefix,
        string defaultScheme,
        string? defaultHost,
        int? defaultPort)
    {
        var appId = values.Get(prefix + "APP_ID");
        var key = values.Get(prefix + "APP_KEY");
        var secret = new Secret(values.Get(prefix + "APP_SECRET"));
        var cluster = values.OptionalString(prefix + "APP_CLUSTER") ?? "mt1";
        var schemeKey = prefix + "SCHEME";
        var scheme = values.Has(schemeKey) ? values.Choice(schemeKey, "http", "https") : defaultScheme;
        var host = values.OptionalString(prefix + "HOST") ?? defaultHost;
        if (host is not null && Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new InvalidDataException(prefix + "HOST");
        var port = values.OptionalNumber(prefix + "PORT", 65535)
            ?? defaultPort
            ?? (scheme == "https" ? 443 : 80);
        var encrypted = values.OptionalBool(prefix + "ENCRYPTED", fallback: scheme == "https");

        return new PusherBroadcastOptions(appId, key, secret, cluster, host, port, scheme, encrypted);
    }

    private static RedisBroadcastOptions? ReadRedis(EnvironmentValues values, string connection)
    {
        if (connection != "redis" && !values.Has("BROADCAST_REDIS_CONNECTION") && !values.Has("BROADCAST_REDIS_PREFIX"))
            return null;

        return new RedisBroadcastOptions(
            values.OptionalString("BROADCAST_REDIS_CONNECTION") ?? "default",
            values.OptionalString("BROADCAST_REDIS_PREFIX") ?? "");
    }

    private static WebSocketBroadcastOptions ReadWebSocket(
        EnvironmentValues values,
        string connection,
        string? environment,
        PusherBroadcastOptions? pusher)
    {
        var path = values.OptionalString("BROADCAST_WEBSOCKET_PATH") ?? "/app/{key}";
        if (!path.StartsWith('/', StringComparison.Ordinal))
            throw new InvalidDataException("BROADCAST_WEBSOCKET_PATH");

        return new WebSocketBroadcastOptions
        {
            Path = path,
            AppId = ReadWithFallback(values, "BROADCAST_WEBSOCKET_APP_ID", pusher?.AppId, "larasharp"),
            Key = ReadWithFallback(values, "BROADCAST_WEBSOCKET_KEY", pusher?.Key, "larasharp-key"),
            Secret = ReadWebSocketSecret(values, connection, environment, pusher),
            PingInterval = ReadSeconds(values, "BROADCAST_WEBSOCKET_PING_INTERVAL", 3600, 30),
            ActivityTimeout = ReadSeconds(values, "BROADCAST_WEBSOCKET_ACTIVITY_TIMEOUT", 86400, 120),
            MaxMessageBytes = values.OptionalNumber("BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES", 10_485_760) ?? 65_536,
            MaxChannelsPerConnection = values.OptionalNumber("BROADCAST_WEBSOCKET_MAX_CHANNELS", 10_000) ?? 100,
            MaxPresenceMembers = values.OptionalNonNegativeNumber("BROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS", 1_000_000) ?? 1000,
        };
    }

    private static string ReadWithFallback(EnvironmentValues values, string key, string? secondary, string fallback) =>
        values.OptionalString(key) ?? secondary ?? fallback;

    private static Secret ReadWebSocketSecret(
        EnvironmentValues values,
        string connection,
        string? environment,
        PusherBroadcastOptions? pusher)
    {
        var configured = values.OptionalString("BROADCAST_WEBSOCKET_SECRET")
            ?? values.OptionalString("BROADCAST_WEBSOCKET_APP_SECRET");
        if (configured is not null)
            return new Secret(configured);
        if (pusher is not null)
            return pusher.Secret;
        if (connection == "websocket" && string.Equals(environment, "production", StringComparison.Ordinal))
            throw new InvalidDataException("BROADCAST_WEBSOCKET_SECRET is required in production when BROADCAST_CONNECTION=websocket.");
        return new Secret("larasharp-secret");
    }

    private static Secret? ReadEncryptionMasterKey(EnvironmentValues values)
    {
        var raw = values.OptionalString("BROADCAST_ENCRYPTION_MASTER_KEY");
        if (raw is null)
            return null;

        Span<byte> decoded = stackalloc byte[32];
        if (!Convert.TryFromBase64String(raw, decoded, out var written) || written != 32)
            throw new InvalidDataException("BROADCAST_ENCRYPTION_MASTER_KEY");
        return new Secret(raw);
    }

    private static TimeSpan ReadSeconds(EnvironmentValues values, string key, int maximum, int defaultSeconds) =>
        TimeSpan.FromSeconds(values.OptionalNumber(key, maximum) ?? defaultSeconds);
}
