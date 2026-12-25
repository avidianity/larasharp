using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Integration.Tenancy.Schedules;
using Larasharp.Tests.Support.Tenancy;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Keeps the tasks that were due during a move in the central database.</summary>
[Trait("Category", "Integration")]
public sealed class CellMissedTaskTests
{
    private const string Rows = """
        select tenants.code, missed.task, to_char(missed.due_at at time zone 'UTC', 'HH24:MI')
        from framework.tenant_missed_tasks as missed
        inner join framework.tenants as tenants on tenants.id = missed.tenant_id
        order by 1, 2
        """;

    [DatabaseFact]
    public Task TaskThatWasDueDuringAMoveRunsOnceInTheNewCell() => CellApp.RunInCellAsync(app => app.UseQueueAsync("cell-a", async source =>
    {
        var key = AddReport(source);
        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await CellApp.BeatAsync(source.Services).ConfigureAwait(false);
        foreach (var time in (string[])["2026-01-01T01:00Z", "2026-01-01T02:00Z"])
            Assert.Equal(["aa:report:tenant is held, so the task runs later"], await RunAtAsync(source, time).ConfigureAwait(false));
        Assert.Equal([$"aa {key} 02:00"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        await CellApp.BeatAsync(source.Services).ConfigureAwait(false);
        Assert.Empty(await RunAtAsync(source, "2026-01-01T02:03Z").ConfigureAwait(false));

        await app.UseQueueAsync("cell-b", async target =>
        {
            Assert.Equal(key, AddReport(target));
            Assert.Equal(["aa:report:ran"], await RunAtAsync(target, "2026-01-01T02:04Z").ConfigureAwait(false));
            Assert.Empty(await RunAtAsync(target, "2026-01-01T02:05Z").ConfigureAwait(false));
            Assert.Equal(["aa report"], await target.ItemsOfAsync("aa").ConfigureAwait(false));
        }).ConfigureAwait(false);
        Assert.Empty(await app.ExecuteAsync(Rows).ConfigureAwait(false));
    }));

    /// <summary>The other release of the cell may still know a task, so only old rows are removed, and never those of another cell.</summary>
    [DatabaseFact]
    public Task TaskThatTheVersionDoesNotKnowIsRemovedAfterADay() => CellApp.RunInCellAsync(app => app.UseQueueAsync("cell-a", async queue =>
    {
        var key = AddReport(queue);
        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await CellApp.BeatAsync(queue.Services).ConfigureAwait(false);
        await app.ExecuteAsync($"""
            insert into framework.tenant_missed_tasks (tenant_id, task, due_at)
            select tenants.id, tasks.task, cast(tasks.due_at as timestamptz)
            from framework.tenants, (values ('{key}', '2026-01-01 00:05Z'), ('old', '2026-01-01 00:05Z'), ('recent', '2026-01-01 00:15Z')) as tasks (task, due_at)
            """).ConfigureAwait(false);

        await RunAtAsync(queue, "2026-01-02T00:10Z").ConfigureAwait(false);

        Assert.Equal(
            new[] { $"aa {key} 00:05", "aa recent 00:15", $"bb {key} 00:05", "bb old 00:05", "bb recent 00:15" }.Order(StringComparer.Ordinal),
            (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Order(StringComparer.Ordinal));
    }));

    [DatabaseFact]
    public Task StoreKeepsTheLatestTimeAndGivesATaskOnce() => CellApp.RunInCellAsync(app => app.UseQueueAsync("cell-a", async queue =>
    {
        var store = queue.Services.GetRequiredService<IMissedTasks>();
        var scope = (await TenantGateModule.FindAsync(queue.Services, "aa").ConfigureAwait(false)).Id.ToString("D");
        var due = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(8));
        foreach (var hours in (int[])[0, 1, -1])
            await store.AddAsync(scope, "report", due.AddHours(hours), CellApp.Token).ConfigureAwait(false);
        Assert.Equal(["report"], (await store.ListAsync(CellApp.Token).ConfigureAwait(false))[scope]);

        var taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.TakeAsync(scope, "report", CellApp.Token))).ConfigureAwait(false);

        Assert.Equal(due.AddHours(1), Assert.Single(taken, static time => time is not null));
        Assert.Empty(await store.ListAsync(CellApp.Token).ConfigureAwait(false));
    }));

    private static string AddReport(TenantQueue queue)
    {
        var schedule = queue.Schedule();
        return schedule.KeyOf(schedule.Write("report").Hourly().PerTenant());
    }

    private static async Task<string[]> RunAtAsync(TenantQueue queue, string time)
    {
        queue.MoveTo(DateTimeOffset.Parse(time, CultureInfo.InvariantCulture));
        await CellApp.BeatAsync(queue.Services).ConfigureAwait(false);
        return (await queue.RunScheduleAsync().ConfigureAwait(false)).Results();
    }
}
