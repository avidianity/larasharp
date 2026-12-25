using Larasharp.Framework.Tenancy.Exceptions;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy;

/// <summary>A random public key that selects a tenant on a host that all tenants share. It proves nothing about the caller.</summary>
/// <param name="Value">The key, which names no tenant.</param>
/// <param name="Purpose">The only kind of request that can use the key.</param>
/// <param name="ExpiresAt">When a replaced key stops working, or null for the current key.</param>
internal sealed partial record TenantKey(string Value, TenantKeyPurpose Purpose, DateTimeOffset? ExpiresAt)
{
    private const string Prefix = "tk_";
    private const int RandomLength = 40;

    internal static string NewValue() => Prefix + RandomNumberGenerator.GetHexString(RandomLength, lowercase: true);

    /// <summary>
    /// Reads the key and its purpose from a request, or returns null without exactly one key.
    /// It needs only the path and the kind of request, so it works before routing and in a proxy.
    /// </summary>
    internal static (string Value, TenantKeyPurpose Purpose)? Read(HttpContext context)
    {
        var keys = (context.Request.Path.Value ?? "").Split('/').Where(static segment => Pattern().IsMatch(segment)).Take(2).ToArray();
        return keys is [var key]
            ? (key, context.WebSockets.IsWebSocketRequest ? TenantKeyPurpose.WebSocket : TenantKeyPurpose.Webhook)
            : null;
    }

    internal static string PurposeToString(TenantKeyPurpose purpose) => purpose switch
    {
        TenantKeyPurpose.Webhook => "webhook",
        TenantKeyPurpose.WebSocket => "websocket",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, "Unknown key purpose."),
    };

    internal static TenantKeyPurpose ParsePurpose(string value) => value switch
    {
        "webhook" => TenantKeyPurpose.Webhook,
        "websocket" => TenantKeyPurpose.WebSocket,
        _ => throw new TenancyException($"'{value}' is not a purpose of a key. Use 'webhook' or 'websocket'."),
    };

    [GeneratedRegex(@"^tk_[0-9a-f]{40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
