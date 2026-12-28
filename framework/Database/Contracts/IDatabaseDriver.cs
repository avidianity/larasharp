using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>
/// Everything that the framework has to know about one kind of database. Code asks for an answer here, and never compares the name of a driver.
/// A driver that can open other databases beside the central one also implements <see cref="IDatabaseServer"/>.
/// </summary>
public interface IDatabaseDriver
{
    string Name { get; }
    IDatabaseMigrationDialect Migrations { get; }

    /// <summary>Gets a value indicating whether a failed statement makes the whole transaction unusable.</summary>
    bool FailedStatementAbortsTransaction { get; }

    /// <summary>Gets a value indicating whether a statement can block its thread while it waits for another writer, also through the asynchronous methods.</summary>
    bool BlocksThreads => false;

    /// <summary>Returns whether a statement referred to a missing table or schema.</summary>
    bool IsMissingTable(DbException exception) => false;

    /// <summary>Gets a query with the schema and the name of each table, without the tables of the database itself.</summary>
    /// <remarks>Only the checks of the testing package need it. A driver without it fails such a check with an error that says so.</remarks>
    SqlQuery ListTables => throw new NotSupportedException($"The database driver '{Name}' does not implement {nameof(ListTables)}.");

    /// <summary>Gets the schema of a table whose name has no schema, or null when the database has no such schema.</summary>
    /// <remarks>Messages leave this schema out. Without an answer of the driver, they show the schema of every table.</remarks>
    string? DefaultSchema => null;

    /// <summary>Reads the settings of the driver. An error names the setting, and never shows a secret.</summary>
    /// <param name="env">The settings, such as <c>DB_DATABASE</c>.</param>
    /// <param name="connection">The name of the new connection.</param>
    /// <param name="basePath">The folder of the application, for a path that is not absolute.</param>
    DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath);

    /// <summary>Tells whether this driver has enough settings in <paramref name="store"/> to open the central database.</summary>
    bool IsConfigured(SettingsStore store) => true;

    /// <summary>Tells whether this driver has enough settings to open the central database.</summary>
    bool IsConfigured(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var store = services.GetService<SettingsStore>() ?? services.GetService<ApplicationOptions>()?.Settings;
        return store is null || IsConfigured(store);
    }

    /// <summary>Reads the settings of the central connection from registered driver settings or the environment.</summary>
    /// <param name="services">The service provider holding registered settings.</param>
    /// <param name="connection">The name of the new connection.</param>
    /// <param name="basePath">The folder of the application, for a path that is not absolute.</param>
    DatabaseConnectionOptions ReadCentralSettings(IServiceProvider services, string connection, string basePath)
    {
        ArgumentNullException.ThrowIfNull(services);
        var env = services.GetService<SettingsStore>()?.CreateEnv()
            ?? services.GetService<ApplicationOptions>()?.Settings.CreateEnv()
            ?? throw new InvalidOperationException("No settings store is registered.");
        return ReadSettings(env, connection, basePath);
    }

    /// <summary>Tells which processes can open the database.</summary>
    StoreReach ReachOf(DatabaseConnectionOptions options);

    /// <summary>
    /// Gives the settings for writes that must not wait for a transaction of the caller. A database with one writer at a time needs a second
    /// database for them.
    /// </summary>
    /// <param name="options">The settings of the connection.</param>
    /// <param name="purpose">A word for the second database, such as <c>cache</c>.</param>
    DatabaseConnectionOptions OutsideTransactions(DatabaseConnectionOptions options, string purpose) => options;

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

    /// <summary>Answers a lookup with the comparison rules of this database. A value that the column cannot hold has no row.</summary>
    /// <remarks><see cref="DatabaseLookupQuery"/> has the parts that every driver needs.</remarks>
    Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken);

    /// <summary>Gives a query that reads every row of a table, so that the caller can turn the values into text and compare two reads.</summary>
    /// <remarks>
    /// The driver chooses the columns and their types: one column with the whole row, or every column as it is stored. The caller turns each value
    /// into text itself. The same row gives the same values each time, but the rows have no fixed order, and the database can escape characters.
    /// Only the checks of the testing package need it. A driver without it fails such a check with an error that says so.
    /// </remarks>
    SqlQuery ReadAsText(string schema, string table) =>
        throw new NotSupportedException($"The database driver '{Name}' does not implement {nameof(ReadAsText)}.");

    /// <summary>Tells why the type cannot hold the values of a result column, or returns null when it can.</summary>
    /// <param name="column">The column, as the database describes it.</param>
    /// <param name="expected">The type to check, or null to check only whether the database describes the column.</param>
    /// <remarks>
    /// Without an answer of the driver, only the exact type fits. That can refuse a type that the driver could read, but it never accepts a wrong one.
    /// </remarks>
    string? ColumnProblem(DbColumn column, Type? expected)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (column.DataType is not { } actual)
            return $"The database driver '{Name}' does not report a type for column '{column.ColumnName}'.";
        return expected is null || actual == expected ? null : $"Column '{column.ColumnName}' expected {expected.Name}, got {actual.Name}.";
    }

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
