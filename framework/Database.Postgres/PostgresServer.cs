using Larasharp.Framework.Database.Contracts;
using Npgsql;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

/// <summary>Opens, creates and recognizes the other databases of a PostgreSQL server.</summary>
internal static class PostgresServer
{
    private const string MaintenanceDatabase = "postgres";

    // The server puts the name between the quotation marks of its own language, for example "app", « app » or „app“.
    private const string QuotationMarks = "\"'`\u00AB\u00BB\u2018\u2019\u201A\u201B\u201C\u201D\u201E\u201F\u2039\u203A\u300C\u300D";

    internal static PostgresConnectionOptions ForDatabase(PostgresConnectionOptions central, DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Database);
        var isCentralServer = IsCentralServer(target);
        return central with
        {
            Host = target.Host ?? central.Host,
            Port = target.Port ?? central.Port,
            Database = target.Database,
            Username = target.Username ?? central.Username,
            Password = target.Password ?? central.Password,
            MaxPoolSize = target.MaxPoolSize ?? central.MaxPoolSize,
            ConnectionString = Change(central.ConnectionString, target),
            ReadHosts = isCentralServer ? central.ReadHosts : [],
            ReadConnectionString = isCentralServer ? Change(central.ReadConnectionString, target) : null,
        };
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "A database name cannot be a parameter, so the driver quotes it.")]
    internal static async Task CreateIfMissingAsync(
        IDatabaseDriver driver, PostgresConnectionOptions central, DatabaseTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Database);
        var options = ForDatabase(central, target with { Database = IsCentralServer(target) ? DatabaseOf(central) : MaintenanceDatabase, MaxPoolSize = 1 });
        // PostgreSQL refuses to create a database inside a transaction, so this never uses a connection of the caller.
        var server = new DatabaseConnection(options.Name, driver, driver.CreateDataSource(options));
        await using var lifetime = server.ConfigureAwait(false);
        if (await server.ExistsAsync($"select 1 from pg_database where datname = {target.Database}", cancellationToken).ConfigureAwait(false))
            return;
        try
        {
            await server.ExecuteAsync(SqlQuery.Raw($"create database {driver.QuoteIdentifier(target.Database)}"), cancellationToken).ConfigureAwait(false);
        }
        catch (DbException error) when (error.SqlState is PostgresErrorCodes.DuplicateDatabase or PostgresErrorCodes.UniqueViolation)
        {
            // Another process created it at the same moment.
        }
    }

    /// <summary>Compares the whole name, because the name of one database can be the start of another one.</summary>
    internal static bool IsMissingDatabase(Exception error, string database) =>
        error is PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName } missing
        && missing.MessageText.Split(QuotationMarks.ToCharArray(), StringSplitOptions.TrimEntries).Contains(database, StringComparer.Ordinal);

    private static bool IsCentralServer(DatabaseTarget target) => target.Host is null && target.Port is null;

    private static string DatabaseOf(PostgresConnectionOptions central) => string.IsNullOrWhiteSpace(central.ConnectionString)
        ? central.Database
        : new NpgsqlConnectionStringBuilder(central.ConnectionString).Database ?? MaintenanceDatabase;

    /// <summary>A connection string wins over every other value, so the target must be inside it.</summary>
    private static string? Change(string? connectionString, DatabaseTarget target)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = target.Database };
        builder.Host = target.Host ?? builder.Host;
        builder.Port = target.Port ?? builder.Port;
        builder.Username = target.Username ?? builder.Username;
        builder.Password = target.Password?.Reveal() ?? builder.Password;
        builder.MaxPoolSize = target.MaxPoolSize ?? builder.MaxPoolSize;
        return builder.ConnectionString;
    }
}
