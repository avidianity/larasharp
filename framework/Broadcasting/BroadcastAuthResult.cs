using System.Text.Json.Serialization;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Outcome of authorizing a user to subscribe to a private or presence broadcast channel.</summary>
public sealed record BroadcastAuthResult
{
    private BroadcastAuthResult(bool authorized, string? auth, string? channelData, string? sharedSecret)
    {
        Authorized = authorized;
        Auth = auth;
        ChannelData = channelData;
        SharedSecret = sharedSecret;
    }

    [JsonIgnore]
    public bool Authorized { get; }

    [JsonPropertyName("auth")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Auth { get; }

    [JsonPropertyName("channel_data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChannelData { get; }

    [JsonPropertyName("shared_secret")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SharedSecret { get; }

    /// <summary>Creates a denied authorization outcome.</summary>
    public static BroadcastAuthResult Denied() => new(authorized: false, auth: null, channelData: null, sharedSecret: null);

    /// <summary>Creates an authorized outcome carrying driver auth metadata.</summary>
    public static BroadcastAuthResult Allowed(string auth, string? channelData = null, string? sharedSecret = null)
    {
        ArgumentNullException.ThrowIfNull(auth);
        return new(authorized: true, auth, channelData, sharedSecret);
    }
}
