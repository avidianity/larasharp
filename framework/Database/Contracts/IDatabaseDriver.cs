using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Minimal driver contract encapsulating SQL dialect, connection pooling, and transient failure semantics.</summary>
public interface IDatabaseDriver
{
    string Name { get; }
    IDatabaseMigrationDialect Migrations { get; }

    DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false);

    string FormatParameter(int index);

    void BindParameter(DbParameter parameter, int index, object? value);

    string QuoteIdentifier(string identifier);

    bool IsTransientFailure(Exception exception);

    Task ApplySessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        DatabaseSessionContext? context,
        CancellationToken cancellationToken = default);

    Task<DatabaseSessionContext?> ReadSessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken = default);
}
