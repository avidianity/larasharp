namespace Larasharp.Framework.Configuration;

/// <summary>Protects configuration values shown by commands.</summary>
public static class ConfigMasking
{
    internal const string Hidden = "***";

    private static readonly string[] ExactSensitiveKeys =
    [
        "app.previous_keys",
    ];

    private static readonly string[] SensitiveTokens =
    [
        "PASSWORD", "SECRET", "TOKEN", "CREDENTIAL", "PRIVATE_KEY", "PASSPHRASE", "API_KEY", "WEBHOOK_URL", "CONNECTION_STRING",
    ];

    internal static bool IsSensitiveKey(string key) =>
        ExactSensitiveKeys.Contains(key, StringComparer.OrdinalIgnoreCase)
        || key.EndsWith("_STORAGE_CONNECTION", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith("_KEYS", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith(".key", StringComparison.OrdinalIgnoreCase)
        || SensitiveTokens.Any(token => key.Contains(token, StringComparison.OrdinalIgnoreCase));

    /// <summary>Tells whether a text can hold a login, or is a URL with a query string or a fragment, even when it is malformed.</summary>
    private static bool HasSensitiveUrlParts(string value)
    {
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0 && value.AsSpan(colon).Contains('@'))
            return true;
        // A question mark or a number sign is normal in a text such as "Support: FAQ #2".
        var isUrl = value is ['/', ..] || value.Contains("://", StringComparison.Ordinal)
            || (colon > 0 && colon + 1 < value.Length && !char.IsWhiteSpace(value[colon + 1]));
        return isUrl && value.AsSpan().ContainsAny('?', '#');
    }

    private static readonly string[] ConnectionCredentialKeys =
    [
        "PASSWORD", "PWD", "SECRET", "TOKEN", "ACCOUNTKEY", "SHAREDACCESSSIGNATURE",
        "ACCESSKEY", "APIKEY", "PASSPHRASE", "CREDENTIAL", "PRIVATEKEY",
    ];

    /// <summary>Tells whether a text looks like a connection string containing credentials.</summary>
    private static bool HasConnectionCredentials(string value)
    {
        if (!value.Contains('=', StringComparison.Ordinal))
            return false;
        foreach (var part in value.Split(';', ','))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
                continue;
            var key = part[..equals].Trim();
            if (ConnectionCredentialKeys.Any(token => key.Contains(token, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    internal static string Mask(string key, string value) =>
        IsSensitiveKey(key) || (key.EndsWith("connection", StringComparison.OrdinalIgnoreCase) && value.Contains('=', StringComparison.Ordinal))
            ? Hidden : MaskCredentials(value);

    /// <summary>Hides credentials in addresses embedded in display text.</summary>
    public static string MaskCredentials(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return HasSensitiveUrlParts(value) || HasConnectionCredentials(value) ? Hidden : value;
    }
}
