using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Removes a cell that never became active, with its login.</summary>
internal sealed class CellRemoval(ControlDatabase central, CellLogins logins)
{
    /// <summary>Refuses while a process of the cell runs, and then removes everything. The row goes last, so a later run still finds what is left.</summary>
    /// <param name="cell">The cell, or null when its row does not exist (any more).</param>
    /// <param name="login">The name of the login.</param>
    /// <param name="server">The server of the tenant databases.</param>
    /// <param name="run">The run of the operation.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    internal async Task RunAsync(CellRow? cell, string login, string? server, OperationRun run, CancellationToken cancellationToken)
    {
        if (cell is not null)
        {
            var use = await CellUse.ReadAsync(central.Sql, cell, cancellationToken).ConfigureAwait(false);
            if (use.FindReason() is { } reason)
                throw new TenancyException($"Cell '{cell.Name}' still has {reason}.");
        }

        await logins.DropAsync(run, server, login, cancellationToken).ConfigureAwait(false);
        if (cell is null)
            return;
        await run.StepAsync($"remove cell '{cell.Name}'", cancellationToken).ConfigureAwait(false);
        await run.Session.Sql.ExecuteAsync("delete_cell", cancellationToken, ("id", cell.Id)).ConfigureAwait(false);
    }
}
