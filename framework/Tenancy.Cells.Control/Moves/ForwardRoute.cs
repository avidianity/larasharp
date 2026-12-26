using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using Npgsql;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>Brings a tenant to another cell with a copy of its database.</summary>
internal sealed class ForwardRoute(ControlDatabase central, MoveCheck check, MoveDatabases databases, ITenantDatabaseCopy copy, TimeProvider time) : MoveRoute
{
    /// <summary>How long <c>cell:prepare</c> gets for its end after the last migration, before the step ends its sessions.</summary>
    private static readonly TimeSpan PrepareEnd = TimeSpan.FromSeconds(10);

    /// <summary>This class ends the wait itself and tells what is missing, so the limit of the step only stops a question that hangs.</summary>
    private static readonly TimeSpan PrepareReserve = TimeSpan.FromMinutes(1);

    internal override async Task<MoveRow> CheckAsync(MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var tenant = await MovingTenant.GetAsync(central.Sql, input.Tenant, cancellationToken).ConfigureAwait(false);
        var cells = await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false);
        var source = cells.Single(cell => cell.Id == tenant.Cell);
        var target = cells.Find(cell => cell.Name == input.Cell) ?? throw new TenancyException($"There is no cell '{input.Cell}'.");
        if (source.Id == target.Id)
            throw new TenancyException($"Tenant '{tenant.Code}' is already in cell '{target.Name}'.");
        MoveCheck.RequireCompatible(source, target);
        MoveCheck.RequireSameKeys(input, source);
        await check.RequireReadyAsync(target, cancellationToken).ConfigureAwait(false);
        await check.RequireLoginAsync(source, cancellationToken).ConfigureAwait(false);
        await check.RequireProcessesAsync(source, cancellationToken).ConfigureAwait(false);
        await check.RequireKnownJobsAsync(tenant.Id, target, cancellationToken).ConfigureAwait(false);

        var id = Guid.CreateVersion7();
        var name = $"{tenant.Code[..Math.Min(tenant.Code.Length, 30)].Replace('-', '_')}_{id:N}";
        var move = new MoveRow(id, tenant.Id, tenant.Code, source.Id, target.Id, tenant.Database, name, source.DatabaseServer, target.DatabaseServer, IsBack: false);
        var pair = await databases.OfAsync(move, cancellationToken).ConfigureAwait(false);
        MoveCheck.RequireKnownMigrations(await databases.ReadMigrationsAsync(pair.Source, cancellationToken).ConfigureAwait(false), target);
        var report = await copy.InspectAsync(pair, cancellationToken).ConfigureAwait(false);
        run.Output.Line(string.Create(
            CultureInfo.InvariantCulture,
            $"  The database has {report.Size / 1048576.0:0.0} MB, and server '{pair.Target.Address}' needs this much free space.{(report.IsBetweenServers ? " The copy goes to another server, which takes longer." : "")}"));
        foreach (var warning in report.Warnings)
            run.Output.Warn(warning);
        return move;
    }

    internal override async Task PrepareAsync(MoveRow move, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var target = await CellRow.GetAsync(central.Sql, input.Cell, cancellationToken).ConfigureAwait(false);
        // The tenant worked until its close, so it can have new jobs since the first check.
        await check.RequireKnownJobsAsync(move.Tenant, target, cancellationToken).ConfigureAwait(false);
        var pair = await databases.OfAsync(move, cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"close database '{move.SourceDatabase}'", cancellationToken).ConfigureAwait(false);
        await copy.FenceAsync(pair, cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"copy it to database '{move.TargetDatabase}'", cancellationToken).ConfigureAwait(false);
        await copy.CopyAsync(pair, cancellationToken).ConfigureAwait(false);
        await run.StepAsync("compare both databases", cancellationToken).ConfigureAwait(false);
        await copy.CheckAsync(pair, cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"prepare the copy for cell '{target.Name}'", cancellationToken).ConfigureAwait(false);
        await copy.PrepareAsync(pair, token => WaitForCellAsync(move, pair, target, input, run, token), PrepareLimitOf(input) + PrepareEnd + PrepareReserve, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task UndoAsync(MoveRow move, CancellationToken cancellationToken) =>
        await copy.UndoAsync(await databases.OfAsync(move, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    internal override async Task TakeAsync(MoveRow move, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken) =>
        await copy.KeepAsync(await databases.OfAsync(move, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    internal override async Task CleanAsync(MoveRow move, OperationRun run, CancellationToken cancellationToken)
    {
        // After a way back, the tenant uses this database again.
        if (await MoveRow.FindAsync(run.Session.Sql, run.Id, cancellationToken).ConfigureAwait(false) is { IsSourceInUse: false })
            run.Output.Line($"  The old database '{move.SourceDatabase}' stays. After 7 days, 'tenant:drop-copy {move.Code}' deletes it.");
    }

    /// <summary>
    /// Waits until the operator has run <c>cell:prepare</c>. The command tells nobody that it ended, so the applied migrations show it.
    /// Without a new migration there is nothing to do, because the copy already belongs to the login of the new cell.
    /// </summary>
    private async Task WaitForCellAsync(
        MoveRow move, TenantDatabaseMove pair, CellRow target, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var all = MoveCheck.Describe(target).Migrations.Tenant.Count;
        var missing = all;
        if (await IsMigratedAsync(cancellationToken).ConfigureAwait(false))
            return;
        run.Output.Line($"  Run this command in cell '{target.Name}' now. The move goes on when all its migrations ran:");
        run.Output.Line($"    cell:prepare {move.Id}");
        if (!await Waiting.UntilAsync(IsMigratedAsync, PrepareLimitOf(input), time, cancellationToken).ConfigureAwait(false))
        {
            throw new TenancyException(
                $"{missing} of the {all} tenant migrations of version {target.Version} did not run in {input.PrepareMinutes} minutes after the move asked for 'cell:prepare {move.Id}'. " +
                "The next move prints this command with another ID. Run it at once then, or allow more time with --prepare-limit. " +
                $"When it said that the database is ready, it ran in an image that is older than the version of cell '{target.Name}'.");
        }

        await Waiting.UntilAsync(
            async token => !await databases.HasSessionsAsync(pair, move.TargetServer, token).ConfigureAwait(false), PrepareEnd, time, cancellationToken).ConfigureAwait(false);

        async Task<bool> IsMigratedAsync(CancellationToken token)
        {
            try
            {
                var applied = await databases.ReadMigrationsAsync(pair.Target, token).ConfigureAwait(false);
                MoveCheck.RequireKnownMigrations(applied, target);
                missing = all - applied.Count;
                return missing == 0;
            }
            catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.QueryCanceled)
            {
                // A migration can lock the table for a moment, and then the next question gets the answer.
                return false;
            }
        }
    }

    private static TimeSpan PrepareLimitOf(MoveTenantInput input) => TimeSpan.FromMinutes(input.PrepareMinutes);
}
