using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>The settings of a connection to a SQLite database.</summary>
/// <param name="Name">The name of the connection.</param>
/// <param name="Database">The path of the file, or <c>:memory:</c> for a database that lives only in this process.</param>
public sealed record SqliteConnectionOptions(string Name, string Database) : DatabaseConnectionOptions(Name, DriverName)
{
    internal string? ModeSource { get; init; }

    internal const string DriverName = "sqlite";
    internal static readonly string DefaultDatabaseDirectory = Path.Combine("database", "tenants");

    /// <summary>Gets the folder for a path that is not absolute, or null for the current folder.</summary>
    public string? BasePath { get; init; }

    /// <summary>Gets the folder for other databases such as tenants, relative to <see cref="BasePath"/>.</summary>
    public string DatabaseDirectory { get; init; } = DefaultDatabaseDirectory;

    /// <summary>Gets a complete connection string, which is used in place of <see cref="Database"/>.</summary>
    public string? ConnectionString { get; init; }

    /// <summary>Gets a value indicating whether SQLite checks foreign keys.</summary>
    public bool ForeignKeys { get; init; } = true;

    /// <summary>Gets how long a statement waits for a lock, or null for the time limit of a statement.</summary>
    public int? BusyTimeoutMilliseconds { get; init; }

    /// <summary>Gets the longest time for one statement, or null for the default of the driver.</summary>
    public int? CommandTimeoutSeconds { get; init; }

    /// <summary>Gets the journal mode, or null for <c>WAL</c>.</summary>
    public string? JournalMode { get; init; }

    /// <summary>Gets how often SQLite waits for the disk, or null for its default.</summary>
    public string? Synchronous { get; init; }

    /// <summary>Uses a complete connection string.</summary>
    public static SqliteConnectionOptions FromConnectionString(string name, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new SqliteConnectionOptions(name, "") { ConnectionString = connectionString };
    }

    /// <summary>Uses the database settings of an application.</summary>
    public static SqliteConnectionOptions FromOptions(DatabaseOptions options, string name = "default")
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new SqliteConnectionOptions(name, options.Database)
        {
            BasePath = options.BasePath,
            DatabaseDirectory = options.DatabaseDirectory ?? DefaultDatabaseDirectory,
            Sticky = options.Sticky,
            ForeignKeys = options.ForeignKeys,
            BusyTimeoutMilliseconds = options.BusyTimeoutMilliseconds,
            CommandTimeoutSeconds = options.CommandTimeoutSeconds,
            JournalMode = options.JournalMode,
            Synchronous = options.Synchronous,
        };
    }

    /// <summary>Refuses the settings of another driver, which a wrong connection name can give.</summary>
    internal static SqliteConnectionOptions From(DatabaseConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options as SqliteConnectionOptions
            ?? throw new ArgumentException($"The connection '{options.Name}' has no settings for the SQLite driver.", nameof(options));
    }
}
