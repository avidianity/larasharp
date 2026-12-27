using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Npgsql;
using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>The settings of a connection to a PostgreSQL server.</summary>
/// <param name="Name">The name of the connection.</param>
/// <param name="Host">The host of the server. Several hosts are separated by commas.</param>
/// <param name="Port">The port of the server.</param>
/// <param name="Database">The name of the database.</param>
/// <param name="Username">The login.</param>
/// <param name="Password">The password of the login.</param>
public sealed record PostgresConnectionOptions(string Name, string Host, int Port, string Database, string Username, Secret Password)
    : DatabaseConnectionOptions(Name, DriverName)
{
    internal const string DriverName = "pgsql";

    /// <summary>Gets a complete connection string, which is used in place of every other value.</summary>
    public string? ConnectionString { get; init; }

    /// <summary>Gets a complete connection string for reads.</summary>
    public string? ReadConnectionString { get; init; }

    /// <summary>Gets the hosts that answer reads. They use the port and the login of the main server.</summary>
    public IReadOnlyList<string> ReadHosts { get; init; } = [];

    /// <summary>Gets the SSL mode of Npgsql, or null for its default.</summary>
    public string? SslMode { get; init; }

    /// <summary>Gets the longest time for one statement, or null for the default of Npgsql.</summary>
    public int? CommandTimeoutSeconds { get; init; }

    /// <summary>Gets the largest number of open connections, or null for the default of Npgsql.</summary>
    public int? MaxPoolSize { get; init; }

    /// <summary>Gets the schemas where PostgreSQL looks for names without a schema, or null for the setting of the login.</summary>
    public string? SearchPath { get; init; }

    /// <summary>Gets the name that PostgreSQL shows for the connections, or null for none.</summary>
    public string? ApplicationName { get; init; }

    /// <inheritdoc />
    public override bool HasReadReplica => !string.IsNullOrWhiteSpace(ReadConnectionString) || ReadHosts.Count > 0;

    /// <inheritdoc />
    public override string? Server => ServerOf();

    /// <summary>Uses a complete connection string.</summary>
    public static PostgresConnectionOptions FromConnectionString(
        string name, string connectionString, string? readConnectionString = null, bool sticky = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new PostgresConnectionOptions(name, "", 0, "", "", new Secret(""))
        {
            ConnectionString = connectionString,
            ReadConnectionString = readConnectionString,
            Sticky = sticky,
        };
    }

    /// <summary>Uses the database settings of an application.</summary>
    public static PostgresConnectionOptions FromOptions(DatabaseOptions options, string name = "default")
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new PostgresConnectionOptions(name, options.Host, options.Port, options.Database, options.Username, options.Password)
        {
            ReadHosts = options.ReadHosts,
            Sticky = options.Sticky,
            SslMode = options.SslMode,
            CommandTimeoutSeconds = options.CommandTimeoutSeconds,
            MaxPoolSize = options.MaxPoolSize,
        };
    }

    /// <summary>Refuses the settings of another driver, which a wrong connection name can give.</summary>
    internal static PostgresConnectionOptions From(DatabaseConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options as PostgresConnectionOptions
            ?? throw new ArgumentException($"The connection '{options.Name}' has no settings for the PostgreSQL driver.", nameof(options));
    }

    /// <summary>Gives the connection string for Npgsql. It contains the password.</summary>
    /// <param name="readOnly">True for the servers that answer reads.</param>
    public string BuildConnectionString(bool readOnly) => PostgresConnectionString.Build(this, readOnly);

    private string? ServerOf()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            return string.IsNullOrWhiteSpace(Host) ? null : string.Create(CultureInfo.InvariantCulture, $"{Host}:{Port}");
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString);
        return string.IsNullOrWhiteSpace(builder.Host) ? null : string.Create(CultureInfo.InvariantCulture, $"{builder.Host}:{builder.Port}");
    }
}
