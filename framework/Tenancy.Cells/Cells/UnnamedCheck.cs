using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Looks for cells on behalf of an installation without a name, which must not work when there are any.
/// It uses the same login and pool as the lookup of a tenant, but reads another table.
/// So that lookup can work while this check gets no answer, for example when a transaction locks the table of the cells.
/// </summary>
internal sealed class UnnamedCheck(IDatabaseManager manager)
{
    internal const string NoAnswer = "The application could not look for cells. Check that the central database runs and that the DB settings are correct.";
    internal const string Unreadable = "The application could not read table 'framework.cells' for one minute, so there may be cells. "
        + $"If this installation belongs to a cell, {SetName}. If there are no cells, look for a transaction that locks this table, and start again.";

    private const string SetName = "set APP_INSTANCE to the name of the cell";

    /// <summary>Tells whether the last check found the tables of the cells, also when it could not read them.</summary>
    internal bool HasTables { get; private set; }

    private EmbeddedSql Sql => CellsSql.On(manager.CentralConnection().OnWrite());

    /// <summary>
    /// Returns why this installation must not work, or null when the database proves that there are no cells.
    /// Every other error means that the database gave no answer, and the caller must not take that for a proof.
    /// </summary>
    internal async Task<string?> FindReasonAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await HasCellsAsync(cancellationToken).ConfigureAwait(false)
                ? "The central database has cells. Set APP_INSTANCE to the name of the cell that this installation runs."
                : null;
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName)
        {
            // Somebody removed the tables between the two queries.
            return null;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return $"There may be cells, but the database login of this application has no right to look for them: {error.MessageText}. "
                + $"If this installation belongs to a cell, {SetName}. If there are no cells, grant the login the missing right. "
                + "It needs connect on the central database, usage on schema 'framework' and select on table 'framework.cells'.";
        }
        catch (PostgresException error) when (error.SqlState.StartsWith("42", StringComparison.Ordinal))
        {
            // The database answers, but the table is not the one that this version knows.
            return $"The application could not read table 'framework.cells', so there may be cells. If this installation belongs to a cell, {SetName}. "
                + "If there are no cells, run 'cell:migrate'.";
        }
    }

    private async Task<bool> HasCellsAsync(CancellationToken cancellationToken)
    {
        HasTables = false;
        HasTables = (await Sql.ListAsync("cell_tables_exist", static reader => reader.GetBoolean(0), cancellationToken).ConfigureAwait(false)).Single();
        return HasTables
            && await Sql.FirstAsync("cells_exist", static reader => reader.GetString(0), cancellationToken).ConfigureAwait(false) is not null;
    }
}
