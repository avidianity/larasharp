using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Reads the SQL that a driver package embeds for its migration table, and runs the statements that all drivers share.</summary>
/// <param name="files">The driver package's embedded queries.</param>
public sealed class MigrationSql(PackageSql files)
{
    /// <summary>Gives the text of one embedded file as a query without parameters.</summary>
    public SqlQuery Read(string name) => SqlQuery.Raw(Text(name));

    /// <summary>Creates the migration history table.</summary>
    public Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.ExecuteAsync(Read("bootstrap"), cancellationToken);
    }

    /// <summary>Reads the recorded migrations.</summary>
    public Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return DatabaseConnection.QueryObservedAsync(
            connection,
            Text("applied"),
            [limit],
            static reader => new AppliedMigration(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)),
            cancellationToken);
    }

    /// <summary>Records an applied migration.</summary>
    public Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(migration);
        return DatabaseConnection.ExecuteObservedAsync(
            connection,
            Text("record"),
            [migration.Name, migration.Checksum, migration.Batch],
            cancellationToken);
    }

    /// <summary>Reads a named SQL resource of this driver.</summary>
    public string Text(string name) => files.Read(name);
}
