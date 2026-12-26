using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Tenants;

/// <summary>
/// Assigns a new tenant to a cell and creates its empty database. The tenant stays <c>provisioning</c>, so nobody serves it.
/// Only the command <c>tenant:create</c> of the cell makes it active, after its migrations.
/// </summary>
internal sealed class NewTenantAction(ControlDatabase central, NewTenantCheck check, NewTenantDatabase database)
    : OperationAction<NewTenantInput>("tenant.create", NewTenantJson.Default.NewTenantInput)
{
    protected override async Task RunAsync(NewTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = await CellRow.GetAsync(central.Sql, input.Cell, cancellationToken).ConfigureAwait(false);
        var tenant = await NewTenantRow.FindAsync(central.Sql, run.Id, cancellationToken).ConfigureAwait(false);
        if (tenant is { IsGivenUp: true })
        {
            await UndoAsync(tenant, cell, run, cancellationToken).ConfigureAwait(false);
            tenant = null;
        }

        // Two commands at the same moment can add two operations, and the second one finds nothing left to do.
        if (tenant is null && await NewTenantRow.FindSameAsync(central.Sql, input.Cell, Write(input), cancellationToken).ConfigureAwait(false) is { } same)
        {
            ShowNext(same, input, run);
            return;
        }

        tenant ??= await AssignAsync(input, cell, run, cancellationToken).ConfigureAwait(false);
        if (tenant.Status == TenantStatus.Provisioning)
            await database.CreateAsync(tenant, cell, run, cancellationToken).ConfigureAwait(false);
        ShowNext(tenant, input, run);
    }

    protected override async Task CancelAsync(NewTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        // The row comes before the database and goes after it, so without a row nothing is left.
        if (await NewTenantRow.FindAsync(central.Sql, run.Id, cancellationToken).ConfigureAwait(false) is not { } tenant)
            return;
        if (tenant is { Status: not TenantStatus.Provisioning, IsGivenUp: false })
            throw Finished(tenant, run);
        var cell = await CellRow.GetAsync(central.Sql, input.Cell, cancellationToken).ConfigureAwait(false);
        await UndoAsync(tenant, cell, run, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Without a row of this operation nothing exists yet, so every refusal here leaves nothing behind.</summary>
    private async Task<NewTenantRow> AssignAsync(NewTenantInput input, CellRow cell, OperationRun run, CancellationToken cancellationToken)
    {
        if (await check.FindProblemAsync(input, cell, cancellationToken).ConfigureAwait(false) is { } problem)
            throw new NothingLeftClosedException(problem);
        await run.StepAsync($"assign tenant '{input.Code}' to cell '{cell.Name}'", cancellationToken).ConfigureAwait(false);
        var tenant = new NewTenantRow(run.Id, input.Code, TenantStatus.Provisioning, NewTenantRow.NewDatabaseName(input.Code), HasCell: true);
        if (await TryAddAsync(tenant, input, cell, run.Session, cancellationToken).ConfigureAwait(false))
            return tenant;
        var current = await CellRow.GetAsync(central.Sql, input.Cell, cancellationToken).ConfigureAwait(false);
        throw new NothingLeftClosedException(
            await check.FindProblemAsync(input, current, cancellationToken).ConfigureAwait(false)
            ?? $"Cell '{cell.Name}' or a name of tenant '{input.Code}' changed at this moment. Nothing was created, so try again.");
    }

    /// <summary>Returns false when the cell takes no tenants any more, or when somebody took a name since the check.</summary>
    private static async Task<bool> TryAddAsync(
        NewTenantRow tenant, NewTenantInput input, CellRow cell, CentralSession session, CancellationToken cancellationToken)
    {
        try
        {
            return await session.TransactionAsync(async () =>
            {
                var added = await session.Sql.ExecuteAsync(
                    "add_new_tenant",
                    cancellationToken,
                    ("id", tenant.Id),
                    ("code", tenant.Code),
                    ("name", input.Name),
                    ("time_zone", input.TimeZone),
                    ("database_name", tenant.DatabaseName),
                    ("cell_id", cell.Id)).ConfigureAwait(false);
                if (added == 0)
                    return false;
                await session.Sql.ExecuteAsync(
                    "add_new_hostnames", cancellationToken, ("tenant_id", tenant.Id), ("hostnames", input.Hostnames.ToArray())).ConfigureAwait(false);
                await CellRouting.RaiseAsync(session, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    private async Task UndoAsync(NewTenantRow tenant, CellRow cell, OperationRun run, CancellationToken cancellationToken)
    {
        // After this step the database can be half dropped already, and nobody can look into it any more.
        if (!tenant.IsGivenUp)
        {
            await database.RequireOwnAsync(tenant, cell, cancellationToken).ConfigureAwait(false);
            // From here the cell cannot finish the tenant, also when its command runs at this moment.
            await run.StepAsync($"take tenant '{tenant.Code}' from cell '{cell.Name}'", cancellationToken).ConfigureAwait(false);
            if (!await ChangeAsync("give_new_tenant_up", tenant, run.Session, cancellationToken).ConfigureAwait(false))
                throw Finished(tenant, run);
        }

        await database.DropAsync(tenant, cell, run, cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"delete tenant '{tenant.Code}'", cancellationToken).ConfigureAwait(false);
        await ChangeAsync("delete_new_tenant", tenant, run.Session, cancellationToken).ConfigureAwait(false);
    }

    private static Task<bool> ChangeAsync(string statement, NewTenantRow tenant, CentralSession session, CancellationToken cancellationToken) =>
        session.TransactionAsync(async () =>
        {
            if (await session.Sql.ExecuteAsync(statement, cancellationToken, ("id", tenant.Id), ("database_name", tenant.DatabaseName)).ConfigureAwait(false) == 0)
                return false;
            await CellRouting.RaiseAsync(session, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private static void ShowNext(NewTenantRow tenant, NewTenantInput input, OperationRun run)
    {
        if (tenant.Status != TenantStatus.Provisioning)
        {
            // The cell finished the tenant after an earlier run, so its database belongs to its users now.
            run.Output.Line($"Tenant '{tenant.Code}' is already {Tenant.StatusToString(tenant.Status)}.");
            return;
        }

        run.Output.Line($"Tenant '{tenant.Code}' belongs to cell '{input.Cell}', but it is not served yet. Run this command in cell '{input.Cell}' to finish it:");
        run.Output.Line($"  {CellCommand.FinishTenant(input.Code, input.Hostnames)}");
        run.Output.Line("Add --seed to run the tenant seeders too.");
    }

    private static TenancyException Finished(NewTenantRow tenant, OperationRun run) => new(
        $"The cell already finished or changed tenant '{tenant.Code}', so its creation cannot be undone. End the operation with 'operation:retry {run.Id}'. It does not change the tenant.");
}
