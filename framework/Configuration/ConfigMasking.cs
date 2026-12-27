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

    /// <summary>Hides logins, query strings and fragments even when a URL is malformed.</summary>
    private static bool HasSensitiveUrlParts(string value)
    {
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        return colon >= 0 && value.AsSpan(colon).ContainsAny('@', '?', '#');
    }

    internal static string Mask(string key, string value) =>
        IsSensitiveKey(key) ? Hidden : MaskUrl(value);

    internal static string MaskUrl(string value) => HasSensitiveUrlParts(value) ? Hidden : value;
}
