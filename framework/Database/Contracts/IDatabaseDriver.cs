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

    /// <summary>Explains an error of this driver without file paths or connection details, or returns null.</summary>
    /// <param name="exception">The error to explain.</param>
    /// <param name="connection">The connection that failed, when it is known. The driver can then also hide a file path that does not look like one.</param>
    string? DescribeFailure(Exception exception, DatabaseConnectionOptions? connection = null) => null;

    /// <summary>
    /// Explains why no connection could be opened, and names the settings to check. The text has no address, login or password. Returns null for
    /// every other error.
    /// </summary>
    string? DescribeConnectionFailure(Exception exception) => null;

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
