using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using System.Data.Common;
using System.Net.Sockets;
using System.Security.Authentication;
using Npgsql;

namespace Larasharp.Framework.Database.Drivers;

/// <summary>PostgreSQL database driver backed by Npgsql.</summary>
public sealed class PostgresDatabaseDriver : IDatabaseDriver
{
    private static readonly PostgresMigrationDialect MigrationDialect = new();

    public string Name => "pgsql";
    public IDatabaseMigrationDialect Migrations => MigrationDialect;

    public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        var connectionString = BuildConnectionString(options, useReadReplica);
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        if (builder.ConnectionStringBuilder.Host?.Contains(',', StringComparison.Ordinal) == true)
        {
            if (useReadReplica)
                builder.ConnectionStringBuilder.TargetSessionAttributes = "prefer-standby";
            return builder.BuildMultiHost();
        }
        return builder.Build();
    }

    public string FormatParameter(int index)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Parameter index cannot be negative.");
        return $"${index + 1}";
    }

    public void BindParameter(DbParameter parameter, int index, object? value)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Parameter index cannot be negative.");
        SqlCommandExecutor.ApplyParameterValue(parameter, value);
    }

    public string QuoteIdentifier(string identifier) => SqlQuery.QuoteDoubleQuotedIdentifier(identifier);

    public bool IsTransientFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres
                && postgres.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
                return true;
        }
        return false;
    }

    /// <inheritdoc />
    public string? DescribeConnectionFailure(Exception exception) => exception switch
    {
        PostgresException refusal => DescribeRefusal(refusal.SqlState),
        // With several hosts, the driver puts the error of each host inside its own.
        DbException { InnerException: DbException host } => DescribeConnectionFailure(host),
        DbException { InnerException: AggregateException hosts } => hosts.InnerExceptions.Select(DescribeConnectionFailure).FirstOrDefault(static reason => reason is not null),
        DbException { InnerException: AuthenticationException } => "The secure connection to the server failed. Check DB_SSLMODE and the certificate of the server.",
        DbException { InnerException: null } => "The server refused the connection. Check DB_PASSWORD and DB_SSLMODE.",
        // On macOS, the driver reports a connection that the server closed while it opened as a plain socket error.
        DbException or SocketException or TimeoutException => "The server does not answer. Check that it runs, and check DB_HOST and DB_PORT.",
        _ => null,
    };

    private static string? DescribeRefusal(string state) => state switch
    {
        PostgresErrorCodes.InvalidPassword => $"The server refused the login ({state}). Check DB_USERNAME and DB_PASSWORD.",
        PostgresErrorCodes.InvalidAuthorizationSpecification => $"The server refused the login ({state}). Check DB_USERNAME, DB_SSLMODE and the access rules of the server.",
        PostgresErrorCodes.InvalidCatalogName => $"The database does not exist ({state}). Check DB_DATABASE.",
        PostgresErrorCodes.InsufficientPrivilege => $"The login has no right to use the database ({state}). Grant it, or check DB_USERNAME and DB_DATABASE.",
        PostgresErrorCodes.TooManyConnections => $"The server has no free connection ({state}). Close some, or raise its limit.",
        PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown => $"The server starts or stops ({state}). Try again.",
        _ => null,
    };

    public async Task ApplySessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        DatabaseSessionContext? context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        context?.Validate();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "select set_config('app.actor', $1, true), set_config('app.request_id', $2, true);";
        AddPositional(command, context?.Actor ?? "");
        AddPositional(command, context?.RequestId ?? "");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseSessionContext?> ReadSessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "select current_setting('app.actor', true), current_setting('app.request_id', true);";
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            var actor = await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(0);
            var requestId = await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(1);
            return string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(requestId)
                ? null
                : new DatabaseSessionContext(actor, requestId);
        }
    }

    internal static string BuildConnectionString(DatabaseConnectionOptions options, bool readOnly)
    {
        if (readOnly && !string.IsNullOrWhiteSpace(options.ReadConnectionString))
            return options.ReadConnectionString;
        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
            return options.ConnectionString;
        var host = readOnly && options.ReadHosts.Count > 0
            ? string.Join(",", options.ReadHosts)
            : options.Host;
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = options.Port,
            Database = options.Database,
            Username = options.Username,
            Password = options.Password.Reveal(),
        };
        ApplyOptionalSettings(builder, options);
        return builder.ConnectionString;
    }

    private static void ApplyOptionalSettings(NpgsqlConnectionStringBuilder builder, DatabaseConnectionOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.SslMode))
        {
            if (!Enum.TryParse<SslMode>(options.SslMode, ignoreCase: true, out var sslMode))
                throw new InvalidDataException($"Unsupported PostgreSQL SslMode '{options.SslMode}'.");
            builder.SslMode = sslMode;
        }
        if (options.CommandTimeoutSeconds is { } timeout)
            builder.CommandTimeout = timeout;
        if (options.MaxPoolSize is { } poolSize)
            builder.MaxPoolSize = poolSize;
        if (options.SearchPath is { } searchPath)
            builder.SearchPath = searchPath;
        if (options.ApplicationName is { } applicationName)
            builder.ApplicationName = applicationName;
    }

    private static void AddPositional(DbCommand command, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
