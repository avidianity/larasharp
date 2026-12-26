using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>The changes of the routing in a move. Each one is a transaction with a new revision, which it returns.</summary>
internal static class MoveChanges
{
    /// <summary>Closes the tenant. No cell admits work for it from then on.</summary>
    internal static Task<Guid> CloseAsync(CentralSession session, Guid operation, MoveRow move, CancellationToken cancellationToken) => ChangeAsync(session, async () =>
        await session.Sql.ExecuteAsync(
            "insert_move",
            cancellationToken,
            ("id", move.Id),
            ("operation", operation),
            ("tenant", move.Tenant),
            ("source_cell", move.SourceCell),
            ("target_cell", move.TargetCell),
            ("source_database", move.SourceDatabase),
            ("target_database", move.TargetDatabase),
            ("source_server", move.SourceServer),
            ("target_server", move.TargetServer),
            ("is_back", move.IsBack)).ConfigureAwait(false) == 1
        && await session.Sql.ExecuteAsync("hold_tenant", cancellationToken, ("move", move.Id), ("tenant", move.Tenant)).ConfigureAwait(false) == 1
            ? null
            : $"Tenant '{move.Code}' changed at this moment.", cancellationToken);

    /// <summary>Gives the tenant and its jobs to the new cell. The tenant stays closed.</summary>
    internal static async Task SwitchAsync(CentralSession session, MoveRow move, MoveTenantInput input, CancellationToken cancellationToken)
    {
        var source = (await CellRow.ListAsync(session.Sql, cancellationToken).ConfigureAwait(false)).Single(cell => cell.Id == move.SourceCell);
        var hasJobs = await session.Sql.IsTrueAsync("job_tables_exist", cancellationToken).ConfigureAwait(false);
        await ChangeAsync(session, async () =>
        {
            if (await session.Sql.ExecuteAsync("switch_tenant", cancellationToken, ("id", move.Id), ("target_cell", move.TargetCell)).ConfigureAwait(false) != 1)
                return $"Cell '{input.Cell}' is not active any more.";
            if (hasJobs)
                await GiveJobsAsync(session, move, source, input, cancellationToken).ConfigureAwait(false);
            return null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens the tenant in its new cell.</summary>
    internal static Task OpenAsync(CentralSession session, MoveRow move, CancellationToken cancellationToken) => ChangeAsync(session, async () =>
        await session.Sql.ExecuteAsync("finish_move", cancellationToken, ("id", move.Id)).ConfigureAwait(false) == 1
            ? null
            : $"Move {move.Id} changed while it ran.", cancellationToken);

    /// <summary>Opens the tenant in the cell that it did not leave.</summary>
    internal static Task RevertAsync(CentralSession session, MoveRow move, string reason, CancellationToken cancellationToken) => ChangeAsync(session, async () =>
        await session.Sql.ExecuteAsync("revert_move", cancellationToken, ("id", move.Id), ("error", reason)).ConfigureAwait(false) == 1
            ? null
            : $"Move {move.Id} changed while it ran.", cancellationToken);

    /// <summary>The name of a queue starts with its cell. After a way back, the old version may not know what the new one queued.</summary>
    private static async Task GiveJobsAsync(CentralSession session, MoveRow move, CellRow source, MoveTenantInput input, CancellationToken cancellationToken)
    {
        (string, object?)[] names = [("tenant", move.Tenant.ToString()), ("source", $"{source.Name}:")];
        if (input.IsBack)
        {
            var reason = $"Tenant '{move.Code}' went back to cell '{input.Cell}'. By the clock of the computer that made this job in cell '{source.Name}', it is newer than the move, so it did not run. An older job can be here too when that clock was wrong. 'queue:retry' runs it.";
            await session.Sql.ExecuteAsync("fail_new_jobs", cancellationToken, [.. names, ("finished", input.Last), ("reason", reason)]).ConfigureAwait(false);
        }

        foreach (var query in (string[])["rename_jobs", "rename_failed_jobs"])
            await session.Sql.ExecuteAsync(query, cancellationToken, [.. names, ("target", $"{input.Cell}:")]).ConfigureAwait(false);
    }

    /// <summary>Undoes the change when the work returns a problem.</summary>
    private static Task<Guid> ChangeAsync(CentralSession session, Func<Task<string?>> work, CancellationToken cancellationToken) =>
        session.TransactionAsync(async () => await work().ConfigureAwait(false) is { } problem
            ? throw new TenancyException(problem)
            : await CellRouting.RaiseAsync(session, cancellationToken).ConfigureAwait(false), cancellationToken);
}
