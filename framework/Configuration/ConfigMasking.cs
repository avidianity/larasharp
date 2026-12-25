namespace Larasharp.Framework.Configuration;

internal static class ConfigMasking
{
    internal const string Hidden = "***";

    private static readonly string[] ExactSensitiveKeys =
    [
        "DB_PASSWORD", "REDIS_CONNECTION", "AZURE_STORAGE_CONNECTION", "FILESYSTEM_KEY",
        "MAIL_PASSWORD", "SENDGRID_API_KEY", "LOG_SLACK_WEBHOOK_URL", "APP_KEY", "APP_PREVIOUS_KEYS",
        "app.previous_keys", "OAUTH_PREVIOUS_KEYS",
    ];

    private static readonly string[] SensitiveTokens =
    [
        "PASSWORD", "SECRET", "TOKEN", "CREDENTIAL", "PRIVATE_KEY", "PASSPHRASE", "API_KEY", "WEBHOOK_URL", "CONNECTION_STRING",
    ];

    internal static bool IsSensitiveKey(string key) =>
        ExactSensitiveKeys.Contains(key, StringComparer.OrdinalIgnoreCase)
        || key.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith(".key", StringComparison.OrdinalIgnoreCase)
        || SensitiveTokens.Any(token => key.Contains(token, StringComparison.OrdinalIgnoreCase));

    internal static string Mask(string key, string value) =>
        IsSensitiveKey(key) ? Hidden : value;
}
