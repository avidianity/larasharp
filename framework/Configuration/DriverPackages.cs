namespace Larasharp.Framework.Configuration;

/// <summary>
/// Maps first-party drivers to packages for the installer and configuration errors.
/// </summary>
internal static class DriverPackages
{
    private static readonly DriverPackage[] Known =
    [
        new("AUTH_GUARD", "jwt", "Larasharp.Authentication.Jwt"),
        new("AUTH_GUARD", "oauth", "Larasharp.OAuth"),
        new("BROADCAST_CONNECTION", "pusher", "Larasharp.Broadcasting.Pusher"),
        new("BROADCAST_CONNECTION", "redis", "Larasharp.Broadcasting.Redis"),
        new("BROADCAST_CONNECTION", "reverb", "Larasharp.Broadcasting.Pusher"),
        new("CACHE_STORE", "database", "Larasharp.Cache.Database"),
        new("CACHE_STORE", "redis", "Larasharp.Cache.Redis"),
        new("DB_CONNECTION", "pgsql", "Larasharp.Database.Postgres"),
        new("DB_CONNECTION", "sqlite", "Larasharp.Database.Sqlite"),
        new("FILESYSTEM_DISK", "azure", "Larasharp.Filesystem.Azure"),
        new("HASH_DRIVER", "argon", "Larasharp.Hashing.Argon2"),
        new("HASH_DRIVER", "argon2i", "Larasharp.Hashing.Argon2"),
        new("HASH_DRIVER", "argon2id", "Larasharp.Hashing.Argon2"),
        new("HASH_DRIVER", "bcrypt", "Larasharp.Hashing.Bcrypt"),
        new("LOG_CHANNEL", "otel", "Larasharp.Telemetry"),
        new("LOG_CHANNEL", "opentelemetry", "Larasharp.Telemetry"),
        new("QUEUE_CONNECTION", "database", "Larasharp.Queue.Database"),
        new("QUEUE_CONNECTION", "redis", "Larasharp.Queue.Redis"),
    ];

    private static readonly HashSet<string> Settings = new(Known.Select(static driver => driver.Setting), StringComparer.OrdinalIgnoreCase)
    {
        "LOG_CHANNEL", "LOG_STACK", "MAIL_MAILER", "MAIL_FAILOVER_MAILERS", "MAIL_ROUNDROBIN_MAILERS",
        "NOTIFICATION_TRANSPORT", "MAINTENANCE_DRIVER",
    };

    internal static bool IsDriverSetting(string key) => Settings.Contains(key);

    internal static DriverPackage? Find(string setting, string name) =>
        Array.Find(Known, driver => driver.Setting == setting && driver.Name == name);
}
