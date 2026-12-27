using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Foundation.Contracts;
using Npgsql;
using System.Data.Common;

namespace Larasharp.Framework.Database.Drivers;

/// <summary>PostgreSQL database driver backed by Npgsql.</summary>
public sealed class PostgresDatabaseDriver : IDatabaseDriver, IDatabaseServer
{
    private static readonly PostgresMigrationDialect MigrationDialect = new();

    public string Name => PostgresConnectionOptions.DriverName;
    public IDatabaseMigrationDialect Migrations => MigrationDialect;

    /// <inheritdoc />
    public bool IsMissingTable(DbException exception) =>
        exception is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName };

    /// <inheritdoc />
    public bool FailedStatementAbortsTransaction => true;

    /// <inheritdoc />
    public string DefaultSchema => "public";

    /// <inheritdoc />
    public SqlQuery ListTables => SqlQuery.Raw(
        "select schemaname, tablename from pg_tables where schemaname not in ('pg_catalog', 'information_schema') order by 1, 2");

    /// <inheritdoc />
    public DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath) => PostgresSettings.Read(env, connection);

    /// <inheritdoc />
    public bool IsConfigured(IServiceProvider services) => services.FindSettings<PostgresSettings>()?.IsConfigured == true;

    /// <inheritdoc />
    public DatabaseConnectionOptions ReadCentralSettings(IServiceProvider services, string connection, string basePath) =>
        (services.FindSettings<PostgresSettings>() ?? throw new InvalidOperationException("No settings store is registered."))
            .ToConnectionOptions(connection);

    /// <inheritdoc />
    public StoreReach ReachOf(DatabaseConnectionOptions options) => StoreReach.Everywhere;

    /// <inheritdoc />
    public DatabaseConnectionOptions OutsideTransactions(DatabaseConnectionOptions options, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var primary = PostgresConnectionOptions.From(options);
        var pool = new NpgsqlConnectionStringBuilder(primary.BuildConnectionString(readOnly: false))
        {
            MinPoolSize = 0,
        };
        pool.MaxPoolSize = Math.Min(pool.MaxPoolSize, 4);
        return PostgresConnectionOptions.FromConnectionString($"{primary.Name}:{purpose}", pool.ConnectionString);
    }

    public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        var connectionString = PostgresConnectionOptions.From(options).BuildConnectionString(useReadReplica);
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
        PostgresParameters.Apply(parameter, value);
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
    public string? DescribeFailure(Exception exception, DatabaseConnectionOptions? connection = null) => PostgresErrors.DescribeFailure(exception);

    /// <inheritdoc />
    public string? DescribeConnectionFailure(Exception exception) => PostgresErrors.DescribeConnectionFailure(exception);

    /// <inheritdoc />
    public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) =>
        PostgresLookup.ExistsAsync(connection, lookup, cancellationToken);

    /// <inheritdoc />
    public SqlQuery ReadAsText(string schema, string table) =>
        SqlQuery.From($"select stored::text from {SqlQuery.Qualified(schema, table)} as stored");

    /// <inheritdoc />
    public string? ColumnProblem(DbColumn column, Type? expected) => PostgresColumns.Problem(column, expected);

    /// <inheritdoc />
    public DatabaseConnectionOptions ForDatabase(DatabaseConnectionOptions central, DatabaseTarget target) =>
        PostgresServer.ForDatabase(PostgresConnectionOptions.From(central), target);

    /// <inheritdoc />
    public Task CreateIfMissingAsync(DatabaseConnectionOptions central, DatabaseTarget target, CancellationToken cancellationToken) =>
        PostgresServer.CreateIfMissingAsync(this, PostgresConnectionOptions.From(central), target, cancellationToken);

    /// <inheritdoc />
    public bool IsMissingDatabase(Exception exception, string database) => PostgresServer.IsMissingDatabase(exception, database);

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

    private static void AddPositional(DbCommand command, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
