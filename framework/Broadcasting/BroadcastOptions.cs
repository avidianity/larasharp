using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Broadcasting driver and built-in WebSocket server settings.</summary>
public sealed record BroadcastOptions(string Default) : ISettings<BroadcastOptions>
{
    /// <inheritdoc />
    public static string Section => "broadcasting";

    public WebSocketBroadcastOptions WebSocket { get; init; } = new();
    public Secret? EncryptionMasterKey { get; init; }

    /// <inheritdoc />
    public static BroadcastOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var secret = env.OptionalSecret("BROADCAST_WEBSOCKET_SECRET")
            ?? env.OptionalSecret("BROADCAST_WEBSOCKET_APP_SECRET")
            ?? new Secret(WebSocketBroadcastOptions.DefaultSecret);
        return new(env.String("BROADCAST_CONNECTION", "null"))
        {
            WebSocket = new WebSocketBroadcastOptions
            {
                Path = env.String("BROADCAST_WEBSOCKET_PATH", "/app/{key}"),
                AppId = env.String("BROADCAST_WEBSOCKET_APP_ID", "larasharp"),
                Key = env.String("BROADCAST_WEBSOCKET_KEY", WebSocketBroadcastOptions.DefaultKey),
                Secret = secret,
                PingInterval = TimeSpan.FromSeconds(env.Int("BROADCAST_WEBSOCKET_PING_INTERVAL", 30)),
                ActivityTimeout = TimeSpan.FromSeconds(env.Int("BROADCAST_WEBSOCKET_ACTIVITY_TIMEOUT", 120)),
                MaxMessageBytes = env.Int("BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES", 65_536),
                MaxChannelsPerConnection = env.Int("BROADCAST_WEBSOCKET_MAX_CHANNELS", 100),
                MaxPresenceMembers = env.Int("BROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS", 1000),
            },
            EncryptionMasterKey = env.OptionalSecret("BROADCAST_ENCRYPTION_MASTER_KEY"),
        };
    }

    /// <summary>Checks the broadcast driver name, WebSocket settings, and encryption master key.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(Default))
            throw SettingsError.Missing("BROADCAST_CONNECTION");
        if (!DriverName.IsValid(Default))
            throw SettingsError.Of("BROADCAST_CONNECTION", "must be a valid driver name.");
        CheckWebSocket(services);
        CheckEncryptionMasterKey();
        services.CheckDriverDependencies<BroadcastOptions>(Default);

        // The factory of this package checks the driver name. A driver of the application needs no name.
        _ = services.GetService<IBroadcastDriver>();
    }

    private void CheckWebSocket(IServiceProvider services)
    {
        if (string.IsNullOrEmpty(WebSocket.Path) || !WebSocket.Path.StartsWith('/', StringComparison.Ordinal))
            throw SettingsError.Of("BROADCAST_WEBSOCKET_PATH", "must start with '/'.");
        CheckWebSocketLimits();
        if (Default == "websocket")
            CheckWebSocketCredentials(services);
    }

    private void CheckWebSocketLimits()
    {
        RequireSeconds("BROADCAST_WEBSOCKET_PING_INTERVAL", WebSocket.PingInterval, 1, 3600);
        RequireSeconds("BROADCAST_WEBSOCKET_ACTIVITY_TIMEOUT", WebSocket.ActivityTimeout, 1, 86400);
        RequireRange("BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES", WebSocket.MaxMessageBytes, 1, 10_485_760);
        RequireRange("BROADCAST_WEBSOCKET_MAX_CHANNELS", WebSocket.MaxChannelsPerConnection, 1, 10_000);
        RequireRange("BROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS", WebSocket.MaxPresenceMembers, 0, 1_000_000);
    }

    internal void CheckWebSocketCredentials(IServiceProvider services)
    {
        var app = services.GetService<AppOptions>() ?? services.GetService<ApplicationOptions>()?.App;
        if (app is null || app.IsLocal || app.IsTesting)
            return;
        if (WebSocket.Secret.IsEmpty || WebSocket.Secret.Reveal() == WebSocketBroadcastOptions.DefaultSecret)
            throw SettingsError.Of("BROADCAST_WEBSOCKET_SECRET", "must be set to a private secret outside local and testing environments.");
        if (string.IsNullOrWhiteSpace(WebSocket.Key) || WebSocket.Key == WebSocketBroadcastOptions.DefaultKey)
            throw SettingsError.Of("BROADCAST_WEBSOCKET_KEY", "must be set outside local and testing environments.");
    }

    private static void RequireSeconds(string setting, TimeSpan value, int min, int max)
    {
        if (value < TimeSpan.FromSeconds(min) || value > TimeSpan.FromSeconds(max))
            throw SettingsError.Of(setting, $"must be between {min} and {max}.");
    }

    private static void RequireRange(string setting, int value, int min, int max)
    {
        if (value < min || value > max)
            throw SettingsError.Of(setting, $"must be between {min} and {max}.");
    }

    private void CheckEncryptionMasterKey()
    {
        if (EncryptionMasterKey is null)
            return;
        Span<byte> decoded = stackalloc byte[32];
        if (!Convert.TryFromBase64String(EncryptionMasterKey.Reveal(), decoded, out var written) || written != 32)
            throw SettingsError.Of("BROADCAST_ENCRYPTION_MASTER_KEY", "must be a base64-encoded 32-byte key.");
    }
}
