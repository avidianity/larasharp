using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Connection settings for a named database connection.</summary>
public sealed record DatabaseConnectionOptions(
    string Name,
    string Driver,
    string Host,
    int Port,
    string Database,
    string Username,
    Secret Password)
{
    private readonly string driver = DatabaseOptions.NormalizeDriver(Driver);

    public string Driver
    {
        get => driver;
        init => driver = DatabaseOptions.NormalizeDriver(value);
    }

    public string? ConnectionString { get; init; }
    public string? ReadConnectionString { get; init; }
    public IReadOnlyList<string> ReadHosts { get; init; } = [];
    public bool Sticky { get; init; } = true;
    public string? SslMode { get; init; }
    public int? CommandTimeoutSeconds { get; init; }
    public int? MaxPoolSize { get; init; }
    public bool ForeignKeys { get; init; } = true;
    public int? BusyTimeoutMilliseconds { get; init; }
    public string? JournalMode { get; init; }
    public string? Synchronous { get; init; }
    public string? BasePath { get; init; }

    /// <summary>Gets the schemas where PostgreSQL looks for names without a schema, or null for the setting of the login.</summary>
    internal string? SearchPath { get; init; }

    /// <summary>Gets the name that PostgreSQL shows for the connections, or null for none.</summary>
    internal string? ApplicationName { get; init; }

    public bool HasReadReplica =>
        !string.IsNullOrWhiteSpace(ReadConnectionString) || ReadHosts.Count > 0;

    public static DatabaseConnectionOptions FromConnectionString(
        string name,
        string driver,
        string connectionString,
        string? readConnectionString = null,
        bool sticky = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(driver);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new DatabaseConnectionOptions(name, driver, "", 0, "", "", new Secret(""))
        {
            ConnectionString = connectionString,
            ReadConnectionString = readConnectionString,
            Sticky = sticky,
        };
    }

    public static DatabaseConnectionOptions FromOptions(DatabaseOptions options, string name = "default")
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new DatabaseConnectionOptions(
            name,
            options.Driver,
            options.Host,
            options.Port,
            options.Database,
            options.Username,
            options.Password)
        {
            ReadHosts = options.ReadHosts,
            Sticky = options.Sticky,
            SslMode = options.SslMode,
            CommandTimeoutSeconds = options.CommandTimeoutSeconds,
            MaxPoolSize = options.MaxPoolSize,
            ForeignKeys = options.ForeignKeys,
            BusyTimeoutMilliseconds = options.BusyTimeoutMilliseconds,
            JournalMode = options.JournalMode,
            Synchronous = options.Synchronous,
            BasePath = options.BasePath,
        };
    }
}
