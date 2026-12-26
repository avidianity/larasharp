using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>
/// Gives the jobs of a tenant that have the name of another cell to the cell that serves it now.
/// A process of the old cell that was silent during a move can still write such a job later.
/// It is one statement, so it needs no operation.
/// </summary>
[CommandSignature("tenant:take-jobs {tenant}", "Give the jobs of a tenant that another cell left behind to the cell of this tenant.")]
internal sealed class TakeJobsCommand(ControlDatabase central) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var tenant = await MovingTenant.GetAsync(Central.Sql, context.Argument("tenant")!, context.CancellationToken).ConfigureAwait(false);
        if (!await Central.Sql.IsTrueAsync("job_tables_exist", context.CancellationToken).ConfigureAwait(false))
            throw new TenancyException("The central database has no tables for jobs, so there is nothing to take.");
        var taken = await Central.Sql.FirstAsync(
            "take_jobs",
            static reader => new { Cell = reader.GetString(0), Waiting = reader.GetInt64(1), Failed = reader.GetInt64(2) },
            context.CancellationToken,
            ("tenant", tenant.Id)).ConfigureAwait(false)
            ?? throw new TenancyException($"Tenant '{tenant.Code}' moves at the moment, or has no cell. Try again after the move.");
        context.Output.Info(
            $"Cell '{taken.Cell}' got {taken.Waiting} waiting and {taken.Failed} failed jobs of tenant '{tenant.Code}'. In this cell, 'queue:failed' shows the failed ones, and 'queue:retry' runs them again.");
        return CommandExitCodes.Success;
    }
}
