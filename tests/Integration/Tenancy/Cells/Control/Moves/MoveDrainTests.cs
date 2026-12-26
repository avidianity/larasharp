using Larasharp.Framework.Console;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Collections.Concurrent;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>What happens to the work that runs while a tenant moves.</summary>
[Trait("Category", "Integration")]
public sealed class MoveDrainTests
{
    private const string Busy = "update framework.cell_instances set busy = (select array_agg(id) from framework.tenants) where role = 'queue' and cell_id = (select id from framework.cells where name = 'cell-a')";

    [DatabaseFact]
    public Task WorkThatDoesNotEndNeverStopsTheTenantForLong() => TwoCells.RunAsync(async cells =>
    {
        // A process that answers can finish its job, so the move waits for it, and then gives up.
        await cells.App.ExecuteAsync(Busy).ConfigureAwait(false);
        var (code, output) = await cells.MoveAsync("--to=cell-b", "--drain-limit=1").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("The work for the tenant did not end in 1 seconds in: Process ", output, StringComparison.Ordinal);
        Assert.Contains("Tenant 'acme' did not move, and works again.", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
        Assert.Single(await cells.DatabasesAsync().ConfigureAwait(false));

        // A silent one can still write, until it counts as ended after 5 minutes. Nobody has to decide that.
        await cells.App.ExecuteAsync("update framework.cell_instances set host = 'lost', seen_revision = null, heartbeat_at = now() - interval '4 minutes 54 seconds' where busy <> '{}'").ConfigureAwait(false);
        await cells.App.ExecuteAsync("insert into framework.cell_instances (id, cell_id, role, host, version, state, heartbeat_at) select gen_random_uuid(), id, 'queue', 'host-1', '1.0.0', 'running', now() + interval '1 hour' from framework.cells where name = 'cell-a'").ConfigureAwait(false);

        // It has an open transaction that nobody ends.
        var lost = new NpgsqlConnection(await cells.AddressAsync().ConfigureAwait(false));
        await using var lifetime = lost.ConfigureAwait(false);
        await lost.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var write = new NpgsqlCommand("begin; insert into items (id, name) values ('2', 'unfinished')", lost);
        await write.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
        output = await cells.RunAsync("tenant:move", "acme", "--to=cell-b", "--drain-limit=1").ConfigureAwait(false);

        Assert.Contains("(queue on lost) does not answer. It counts as ended after 5 minutes without an answer.", output, StringComparison.Ordinal);
        Assert.Contains("(queue on lost) does not answer, and it now counts as ended.", output, StringComparison.Ordinal);
        using var commit = new NpgsqlCommand("commit", lost);
        await Assert.ThrowsAnyAsync<NpgsqlException>(() => commit.ExecuteNonQueryAsync(CellApp.Token)).ConfigureAwait(false);
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);
    });

    /// <summary>A tenant that stays closed is worse than a process that reads the routing later, because that one only refuses requests.</summary>
    [DatabaseFact]
    public Task AProcessThatDoesNotFollowAfterTheSwitchDoesNotKeepTheTenantClosed() => TwoCells.RunAsync(async cells =>
    {
        await cells.App.ExecuteAsync("""
            insert into framework.cell_instances (id, cell_id, role, host, version, state, heartbeat_at)
            select gen_random_uuid(), id, 'serve', 'late', '1.0.0', 'running', now() + interval '1 hour' from framework.cells where name = 'cell-b'
            union all
            select gen_random_uuid(), null, 'router', 'late', '1.0.0', 'running', now() + interval '1 hour'
            """).ConfigureAwait(false);

        var output = await cells.ToAsync("cell-b").ConfigureAwait(false);

        Assert.Contains("(serve on late) does not know the new cell of the tenant yet.", output, StringComparison.Ordinal);
        Assert.Contains("(router on late) does not know the new cell of the tenant yet.", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);
    }, second: null, new FastTime());

    /// <summary>A process that was silent for longer than 5 minutes can come back, and then its job fails under the name of the old cell.</summary>
    [DatabaseFact]
    public Task AJobThatFailsInTheOldCellAfterTheMoveCanRunAgain() => TwoCells.RunAsync(async cells =>
    {
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        await cells.AddJobsAsync("cell-a", "late:mail").ConfigureAwait(false);
        await cells.App.ExecuteAsync("delete from framework.jobs").ConfigureAwait(false);
        var id = (await cells.App.ExecuteAsync("select uuid from framework.failed_jobs").ConfigureAwait(false)).Single();
        cells.Use("cell-b");
        Assert.NotEqual(0, (await cells.App.Workspace.TryRunAsync("queue:retry", id).ConfigureAwait(false)).ExitCode);
        Assert.Contains(
            "Queue 'cell-a:late:mail' has 1 failed jobs of tenant 'acme', but the cell of this tenant does not read this queue. Give it these jobs with 'tenant:take-jobs acme'.",
            (await cells.Cell.Control.RunAsync("server:check").ConfigureAwait(false)).Output,
            StringComparison.Ordinal);

        var output = await cells.RunAsync("tenant:take-jobs", "acme").ConfigureAwait(false);

        Assert.Contains("Cell 'cell-b' got 0 waiting and 1 failed jobs of tenant 'acme'. In this cell, 'queue:failed' shows the failed ones, and 'queue:retry' runs them again.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("take-jobs", (await cells.Cell.Control.RunAsync("server:check").ConfigureAwait(false)).Output, StringComparison.Ordinal);
        await cells.App.Workspace.RunAsync("queue:retry", id).ConfigureAwait(false);
        Assert.Equal(["cell-b:late:mail"], await cells.App.ExecuteAsync("select queue from framework.jobs").ConfigureAwait(false));
        Assert.Contains("got 0 waiting and 0 failed jobs", await cells.RunAsync("tenant:take-jobs", "acme").ConfigureAwait(false), StringComparison.Ordinal);

        // A move gives the jobs to its new cell itself, so nobody may change them meanwhile.
        await cells.FailAtAsync("open tenant").ConfigureAwait(false);
        await cells.MoveAsync("--back", "--discard-changes").ConfigureAwait(false);
        var (code, refusal) = await cells.Cell.Control.RunAsync("tenant:take-jobs", "acme").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("Tenant 'acme' moves at the moment, or has no cell. Try again after the move.", refusal, StringComparison.Ordinal);
    });

    /// <summary>Both cells work without a pause. Every request that a cell accepts must succeed, and its row and its job must exist once.</summary>
    [DatabaseFact]
    public Task NoWriteAndNoJobIsLostOrDoubled() => TwoCells.RunAsync(async cells =>
    {
        var written = new ConcurrentBag<string>(["first"]);
        var refused = 0;
        var number = 0;
        cells.Use("cell-a");
        await cells.App.UseQueueAsync("cell-a", async old =>
        {
            cells.Use("cell-b");
            await cells.App.UseQueueAsync("cell-b", async made =>
            {
                using var stop = new CancellationTokenSource();
                Task[] working = [WorkAsync(old, stop.Token), WorkAsync(made, stop.Token)];
                await CellApp.WaitAsync(() => Task.FromResult(written.Count > 20)).ConfigureAwait(false);

                await cells.ToAsync("cell-b").ConfigureAwait(false);

                var moved = written.Count;
                await CellApp.WaitAsync(() => Task.FromResult(working.Any(static work => work.IsCompleted) || written.Count > moved + 20)).ConfigureAwait(false);
                await stop.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(working).ConfigureAwait(false);
                await made.DrainAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);

        Assert.True(refused > 0);
        Assert.Empty(await cells.App.ExecuteAsync("select queue from framework.jobs union all select exception from framework.failed_jobs").ConfigureAwait(false));
        await cells.AssertServedByAsync("cell-b", [.. written]).ConfigureAwait(false);

        async Task WorkAsync(TenantQueue queue, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                await CellApp.BeatAsync(queue.Services).ConfigureAwait(false);
                var name = $"{Interlocked.Increment(ref number)}";
                try
                {
                    await TenancyWorkspace.InTenantAsync(queue.Services, "acme", async services =>
                    {
                        await TwoCells.AddItemAsync(services, name).ConfigureAwait(false);
                        written.Add(name);
                        await services.GetRequiredService<QueueManager>().DispatchAsync(new TenantJob { Name = $"job {name}" }, CellApp.Token).ConfigureAwait(false);
                        written.Add($"job {name}");
                    }).ConfigureAwait(false);
                }
                catch (TenantUnavailableException)
                {
                    Interlocked.Increment(ref refused);
                }

                await queue.WorkAsync().ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(10), CellApp.Token).ConfigureAwait(false);
            }
        }
    });
}
