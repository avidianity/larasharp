using Larasharp.Framework.Foundation;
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

    /// <summary>Returns every path segment that has the form of a key. Several of them name no tenant.</summary>
    internal static string[] Read(PathString path) => [.. (path.Value ?? "").Split('/').Where(static segment => Pattern().IsMatch(segment))];

    /// <summary>Returns the only purpose that an endpoint accepts. The headers of the request cannot change it, and no endpoint accepts no sockets.</summary>
    internal static TenantKeyPurpose PurposeOf(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<ScopeSocketMetadata>() is null ? TenantKeyPurpose.Webhook : TenantKeyPurpose.WebSocket;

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
