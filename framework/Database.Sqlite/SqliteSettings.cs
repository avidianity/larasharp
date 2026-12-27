using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Database;

/// <summary>Reads the settings of the SQLite driver.</summary>
internal static class SqliteSettings
{
    private const int LongestTimeout = 3600;
    private const int LongestBusyTimeout = 3_600_000;

    internal static SqliteConnectionOptions Read(Env env, string connection, string basePath)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        foreach (var key in (string[])["DB_READ_HOSTS", "DB_SSLMODE"])
        {
            if (env.OptionalString(key) is not null)
                throw SettingsError.Of(key, "is not supported by the sqlite database driver.");
        }

        return new SqliteConnectionOptions(connection, env.OptionalString("DB_DATABASE") ?? throw SettingsError.Missing("DB_DATABASE"))
        {
            BasePath = basePath,
            DatabaseDirectory = env.String("DB_SQLITE_DIR", SqliteConnectionOptions.DefaultDatabaseDirectory),
            Sticky = env.Bool("DB_STICKY", true),
            ForeignKeys = env.Bool("DB_FOREIGN_KEYS", true),
            BusyTimeoutMilliseconds = Number(env, "DB_BUSY_TIMEOUT", LongestBusyTimeout),
            CommandTimeoutSeconds = Number(env, "DB_TIMEOUT", LongestTimeout),
            JournalMode = Mode(env, "DB_JOURNAL_MODE", SqliteConnectionSettings.JournalModes),
            Synchronous = Mode(env, "DB_SYNCHRONOUS", SqliteConnectionSettings.SynchronousModes),
        };
    }

    private static int? Number(Env env, string key, int maximum) => env.OptionalInt(key) switch
    {
        null => null,
        { } value when value >= 0 && value <= maximum => value,
        _ => throw SettingsError.Of(key, $"must be a number from 0 to {maximum}."),
    };

    private static string? Mode(Env env, string key, IReadOnlyList<string> allowed) => env.OptionalString(key) switch
    {
        null => null,
        { } value when allowed.Contains(value, StringComparer.OrdinalIgnoreCase) => value.ToUpperInvariant(),
        _ => throw SettingsError.Of(key, $"must be one of: {string.Join(", ", allowed)}."),
    };
}
