using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Contracts;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Keeps the tasks that were due while their tenant was held, until a scheduler of its cell runs them.</summary>
internal sealed class CellMissedTasks(IDatabaseManager manager, CellProcess process, Schedule schedule, TimeProvider time) : IMissedTasks
{
    /// <summary>Two versions of a cell run side by side during a deploy, so a task that one of them does not know is kept for a while.</summary>
    private static readonly TimeSpan UnknownTaskLifetime = TimeSpan.FromDays(1);

    private EmbeddedSql Sql => CellsSql.On(manager.CentralConnection().OnWrite());

    public async Task<ILookup<string, string>> ListAsync(CancellationToken cancellationToken)
    {
        var rows = await Sql.ListAsync(
            "list_missed_tasks",
            static reader => (Tenant: reader.Get<Guid>(0), Task: reader.GetString(1), DueAt: reader.Get<DateTimeOffset>(2)),
            cancellationToken,
            ("cell", process.Cell)).ConfigureAwait(false);
        if (rows.Count > 0)
        {
            var known = schedule.Jobs.Where(static job => job.IsPerScope && job.RepeatSeconds is null).Select(schedule.KeyOf).ToHashSet(StringComparer.Ordinal);
            var dueBefore = time.GetUtcNow() - UnknownTaskLifetime;
            foreach (var row in rows.Where(row => row.DueAt < dueBefore && !known.Contains(row.Task)))
            {
                await Sql.ExecuteAsync(
                    "delete_unknown_task", cancellationToken, ("tenant_id", row.Tenant), ("task", row.Task), ("due_before", dueBefore)).ConfigureAwait(false);
            }
        }

        return rows.ToLookup(static row => row.Tenant.ToString("D"), static row => row.Task, StringComparer.Ordinal);
    }

    public Task AddAsync(string scope, string task, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync("add_missed_task", cancellationToken, ("tenant_id", Guid.Parse(scope)), ("task", task), ("due_at", dueAt.ToUniversalTime()));

    public async Task<DateTimeOffset?> TakeAsync(string scope, string task, CancellationToken cancellationToken)
    {
        var taken = await Sql.ListAsync(
            "take_missed_task", static reader => reader.Get<DateTimeOffset>(0), cancellationToken, ("tenant_id", Guid.Parse(scope)), ("task", task)).ConfigureAwait(false);
        return taken is [var dueAt] ? dueAt : null;
    }
}
