using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class DatabaseConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Database = new DatabaseOptions(
            Host: env.String("DB_HOST", config.Database.Host),
            Port: env.Int("DB_PORT", config.Database.Port),
            Database: env.String("DB_DATABASE", config.Database.Database),
            Username: env.String("DB_USERNAME", config.Database.Username),
            Password: env.Secret("DB_PASSWORD", config.Database.Password))
        {
            Driver = env.String("DB_CONNECTION", "pgsql"),
            ReadHosts = env.List("DB_READ_HOSTS"),
            Sticky = env.Bool("DB_STICKY", true),
            SslMode = env.OptionalString("DB_SSLMODE"),
            CommandTimeoutSeconds = env.OptionalInt("DB_TIMEOUT"),
            MaxPoolSize = env.OptionalInt("DB_MAX_POOL_SIZE"),
            RequireHistoryTriggers = env.Bool("DB_REQUIRE_HISTORY_TRIGGERS", true),
            ForeignKeys = env.Bool("DB_FOREIGN_KEYS", config.Database.ForeignKeys),
            BusyTimeoutMilliseconds = env.OptionalInt("DB_BUSY_TIMEOUT") ?? config.Database.BusyTimeoutMilliseconds,
            JournalMode = env.OptionalString("DB_JOURNAL_MODE") ?? config.Database.JournalMode,
            Synchronous = env.OptionalString("DB_SYNCHRONOUS") ?? config.Database.Synchronous,
            DatabaseDirectory = env.OptionalString("DB_SQLITE_DIR") ?? config.Database.DatabaseDirectory,
            BasePath = config.Database.BasePath,
        };
    }
}
