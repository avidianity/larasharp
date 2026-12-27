namespace Larasharp.Framework.Configuration;

internal static class ConfigMasking
{
    internal const string Hidden = "***";

    private static readonly string[] ExactSensitiveKeys =
    [
        "DB_PASSWORD", "REDIS_CONNECTION",
        "MAIL_PASSWORD", "SENDGRID_API_KEY", "APP_KEY", "APP_PREVIOUS_KEYS",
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

    internal static string Mask(string key, string value) =>
        IsSensitiveKey(key) ? Hidden : MaskUrl(value);

    internal static string MaskUrl(string value) => HasSensitiveUrlParts(value) ? Hidden : value;
}
