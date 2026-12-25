using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Processes;

/// <summary>
/// Waits until other processes follow a change of the routing. Both rules are here, so every action uses the same ones.
/// The revision must come from <see cref="CellRouting.RaiseAsync"/> in the same run of the operation.
/// </summary>
internal static class ProcessWait
{
    /// <summary>
    /// Waits until each router, or each process of a cell, uses the revision.
    /// A silent process needs no wait, because it admits nothing until it has read the tenants again.
    /// The operator learns which one it is. Requests that a router sent just before can still be on their way.
    /// </summary>
    /// <param name="run">The run of the operation.</param>
    /// <param name="cell">The cell, or null for the routers.</param>
    /// <param name="revision">The revision of the change.</param>
    /// <param name="limit">The longest time to wait.</param>
    /// <param name="time">The clock for the limit.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>The processes that answer, but still use an older revision. It is empty when the change is complete.</returns>
    internal static async Task<IReadOnlyList<ProcessRow>> ForRevisionAsync(
        OperationRun run, Guid? cell, Guid revision, TimeSpan limit, TimeProvider time, CancellationToken cancellationToken)
    {
        List<ProcessRow> open = [];
        HashSet<Guid> told = [];
        await Waiting.UntilAsync(async token =>
        {
            open = await ProcessRow.ListAsync(run.Session.Sql, cell, token).ConfigureAwait(false);
            foreach (var process in open)
            {
                if (process.StandingAt(revision) is ProcessStanding.Silent or ProcessStanding.Ended && told.Add(process.Id))
                    run.Output.Warn($"{NameOf(process)} does not answer. The change does not wait for it, because it takes no new work until it has read the tenants again.");
            }

            open.RemoveAll(process => process.StandingAt(revision) != ProcessStanding.Waiting);
            return open.Count == 0;
        }, limit, time, cancellationToken).ConfigureAwait(false);
        return open;
    }

    /// <summary>
    /// Waits until no process of a cell works for a tenant that was closed before.
    /// The limit is only for processes that answer. A silent one can still finish older work, so the wait for it ends only when it
    /// counts as ended, and the operator then learns which process that is.
    /// </summary>
    /// <param name="run">The run of the operation.</param>
    /// <param name="cell">The cell that serves the tenant.</param>
    /// <param name="tenant">The closed tenant.</param>
    /// <param name="revision">The revision that closed it.</param>
    /// <param name="limit">The longest time to wait for a process that answers.</param>
    /// <param name="time">The clock for the limit.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>The processes that can still work for the tenant. Open the tenant again when it is not empty.</returns>
    internal static async Task<IReadOnlyList<ProcessRow>> ForTenantAsync(
        OperationRun run, Guid cell, Guid tenant, Guid revision, TimeSpan limit, TimeProvider time, CancellationToken cancellationToken)
    {
        List<ProcessRow> open = [];
        HashSet<(Guid Process, ProcessStanding Standing)> told = [];
        var startedAt = time.GetTimestamp();
        await Waiting.UntilAsync(async token =>
        {
            open = await ProcessRow.ListAsync(run.Session.Sql, cell, token).ConfigureAwait(false);
            foreach (var process in open)
                Tell(process, process.StandingAt(revision, tenant));
            open.RemoveAll(process => process.StandingAt(revision, tenant) is ProcessStanding.Confirmed or ProcessStanding.Ended);
            return open.Count == 0
                || (time.GetElapsedTime(startedAt) >= limit && open.Exists(process => process.StandingAt(revision, tenant) == ProcessStanding.Waiting));
        }, TimeSpan.MaxValue, time, cancellationToken).ConfigureAwait(false);
        return open;

        void Tell(ProcessRow process, ProcessStanding standing)
        {
            if (standing is not (ProcessStanding.Silent or ProcessStanding.Ended) || !told.Add((process.Id, standing)))
                return;
            var name = NameOf(process);
            run.Output.Warn(standing == ProcessStanding.Silent
                ? $"{name} does not answer. It counts as ended after {ProcessRow.EndedAfter.TotalMinutes:0} minutes without an answer."
                : $"{name} does not answer, and it now counts as ended. Make sure that it does not run any more, because its old work could still write files or call other systems.");
        }
    }

    private static string NameOf(ProcessRow process) => $"Process {process.Id} ({process.Role} on {process.Host})";
}
