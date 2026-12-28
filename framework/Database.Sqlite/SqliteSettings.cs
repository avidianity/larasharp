using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>The settings of the SQLite database driver.</summary>
public sealed record SqliteSettings : ISettings<SqliteSettings>
{
    private const int LongestTimeout = 3600;
    private const int LongestBusyTimeout = 3_600_000;

    /// <inheritdoc />
    public static string Section => "database.sqlite";

    public string Database { get; init; } = "";
    public string DatabaseDirectory { get; init; } = SqliteConnectionOptions.DefaultDatabaseDirectory;
    public bool Sticky { get; init; } = true;
    public bool ForeignKeys { get; init; } = true;
    public int? BusyTimeoutMilliseconds { get; init; }
    public int? CommandTimeoutSeconds { get; init; }
    public string? JournalMode { get; init; }
    public string? Synchronous { get; init; }
    public string? BasePath { get; init; }
    internal bool HasUnsupportedReadHosts { get; init; }
    internal bool HasUnsupportedSslMode { get; init; }

    /// <summary>Gets a value indicating whether a SQLite database path or <c>:memory:</c> is configured.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Database);

    /// <inheritdoc />
    public static SqliteSettings Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (env.OptionalString("TENANCY_SQLITE_DIR") is not null)
            throw SettingsError.Of("TENANCY_SQLITE_DIR", "is now DB_SQLITE_DIR.");
        return new()
        {
            Database = env.String("DB_DATABASE", ""),
            DatabaseDirectory = env.String("DB_SQLITE_DIR", SqliteConnectionOptions.DefaultDatabaseDirectory),
            Sticky = env.Bool("DB_STICKY", defaultValue: true),
            ForeignKeys = env.Bool("DB_FOREIGN_KEYS", defaultValue: true),
            BusyTimeoutMilliseconds = env.OptionalInt("DB_BUSY_TIMEOUT"),
            CommandTimeoutSeconds = env.OptionalInt("DB_TIMEOUT"),
            JournalMode = env.OptionalString("DB_JOURNAL_MODE"),
            Synchronous = env.OptionalString("DB_SYNCHRONOUS"),
            HasUnsupportedReadHosts = env.OptionalString("DB_READ_HOSTS") is not null,
            HasUnsupportedSslMode = env.OptionalString("DB_SSLMODE") is not null,
        };
    }

    /// <summary>Checks unsupported settings, ranges, and required database path when SQLite is selected.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var database = services.GetService<DatabaseOptions>();
        var selected = database?.ResolveDriverName(services);
        if (selected != SqliteConnectionOptions.DriverName)
            return;

        CheckOptions();
        if (!IsConfigured && DatabaseOptions.IsRequired(services))
            throw SettingsError.Missing("DB_DATABASE");
    }

    /// <summary>Creates connection options after checking required values and ranges.</summary>
    public SqliteConnectionOptions ToConnectionOptions(string connection = "default", string? basePath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        CheckOptions();
        if (string.IsNullOrWhiteSpace(Database))
            throw SettingsError.Missing("DB_DATABASE");
        return new SqliteConnectionOptions(connection, Database)
        {
            BasePath = string.IsNullOrWhiteSpace(BasePath) ? basePath : BasePath,
            DatabaseDirectory = DatabaseDirectory,
            Sticky = Sticky,
            ForeignKeys = ForeignKeys,
            BusyTimeoutMilliseconds = BusyTimeoutMilliseconds,
            CommandTimeoutSeconds = CommandTimeoutSeconds,
            JournalMode = JournalMode?.ToUpperInvariant(),
            Synchronous = Synchronous?.ToUpperInvariant(),
        };
    }

    internal static SqliteConnectionOptions Read(Env env, string connection, string basePath) =>
        Read(env).ToConnectionOptions(connection, basePath);

    private void CheckOptions()
    {
        CheckSupportedOptions();
        CheckTimeouts();
        CheckPragmas();
    }

    private void CheckSupportedOptions()
    {
        if (HasUnsupportedReadHosts)
            throw SettingsError.Of("DB_READ_HOSTS", "is not supported by the sqlite database driver.");
        if (HasUnsupportedSslMode)
            throw SettingsError.Of("DB_SSLMODE", "is not supported by the sqlite database driver.");
    }

    private void CheckTimeouts()
    {
        if (BusyTimeoutMilliseconds is < 0 or > LongestBusyTimeout)
            throw SettingsError.Of("DB_BUSY_TIMEOUT", $"must be a number from 0 to {LongestBusyTimeout}.");
        if (CommandTimeoutSeconds is < 1 or > LongestTimeout)
            throw SettingsError.Of("DB_TIMEOUT", $"must be a number from 1 to {LongestTimeout}.");
    }

    private void CheckPragmas()
    {
        if (JournalMode is not null && !SqliteConnectionSettings.JournalModes.Contains(JournalMode, StringComparer.OrdinalIgnoreCase))
            throw SettingsError.Of("DB_JOURNAL_MODE", $"must be one of: {string.Join(", ", SqliteConnectionSettings.JournalModes)}.");
        if (Synchronous is not null && !SqliteConnectionSettings.SynchronousModes.Contains(Synchronous, StringComparer.OrdinalIgnoreCase))
            throw SettingsError.Of("DB_SYNCHRONOUS", $"must be one of: {string.Join(", ", SqliteConnectionSettings.SynchronousModes)}.");
    }
}
