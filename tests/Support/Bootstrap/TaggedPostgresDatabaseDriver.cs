using System.Data.Common;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Npgsql;

namespace Larasharp.Tests.Support.Bootstrap;

internal sealed class TaggedPostgresDatabaseDriver : IDatabaseDriver
{
    private readonly PostgresDatabaseDriver inner = new();

    public string Name => inner.Name;
    public IDatabaseMigrationDialect Migrations => inner.Migrations;

    public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        var builder = new NpgsqlConnectionStringBuilder(PostgresDatabaseDriver.BuildConnectionString(options, useReadReplica))
        {
            ApplicationName = useReadReplica ? "larasharp-read" : "larasharp-write",
        };
        return new NpgsqlDataSourceBuilder(builder.ConnectionString).Build();
    }

    public string FormatParameter(int index) => inner.FormatParameter(index);
    public void BindParameter(DbParameter parameter, int index, object? value) => inner.BindParameter(parameter, index, value);
    public string QuoteIdentifier(string identifier) => inner.QuoteIdentifier(identifier);
    public bool IsTransientFailure(Exception exception) => inner.IsTransientFailure(exception);

    public Task ApplySessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        DatabaseSessionContext? context,
        CancellationToken cancellationToken = default) =>
        inner.ApplySessionContextAsync(connection, transaction, context, cancellationToken);

    public Task<DatabaseSessionContext?> ReadSessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken = default) =>
        inner.ReadSessionContextAsync(connection, transaction, cancellationToken);
}
