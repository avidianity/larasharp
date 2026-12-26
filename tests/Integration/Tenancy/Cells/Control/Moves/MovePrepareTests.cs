using System.Diagnostics;
using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>The part of a move that a person does in the new cell, and what changes while the old cell still works.</summary>
[Trait("Category", "Integration")]
public sealed class MovePrepareTests
{
    /// <summary>An image that is older than the version of the cell also says that the database is ready.</summary>
    [DatabaseFact]
    public Task AMoveNamesTheMigrationsThatNobodyRan() => TwoCells.RunAsync(async cells =>
    {
        await cells.UpgradeAsync().ConfigureAwait(false);
        var hold = await cells.Cell.HoldAsync("copy it").ConfigureAwait(false);
        await using var lifetime = hold.ConfigureAwait(false);
        var moving = cells.MoveAsync("--to=cell-b", "--prepare-limit=1");
        await CellApp.WaitAsync(cells.Cell.IsHeldAsync).ConfigureAwait(false);
        var id = (await cells.App.ExecuteAsync("select id from framework.tenant_moves").ConfigureAwait(false)).Single();
        cells.Use("cell-b");
        var early = await cells.App.Workspace.TryRunAsync("cell:prepare", id).ConfigureAwait(false);
        Assert.Contains("is not open for cell 'cell-b' yet. The move opens it after the copy, and then prints this command.", early.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("backup", early.Output, StringComparison.Ordinal);
        await hold.CloseAsync().ConfigureAwait(false);
        var started = Stopwatch.StartNew();

        var (code, output) = await moving.ConfigureAwait(false);

        // The clock is 20 times as fast, so 1 minute takes 3 seconds, and the 15 minutes without the option take 45.
        Assert.InRange(started.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(40));
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"did not run in 1 minutes after the move asked for 'cell:prepare {id}'. The next move prints this command with another ID. Run it at once then, or allow more time with --prepare-limit. When it said that the database is ready, it ran in an image that is older than the version of cell 'cell-b'.", output, StringComparison.Ordinal);
        Assert.Matches("1 of the [0-9]+ tenant migrations of version ", output);
        Assert.Contains("Tenant 'acme' did not move, and works again.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Repeat the step", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
    }, second: null, new FastTime());

    /// <summary>Between the check and the close, the tenant works and can change everything.</summary>
    [DatabaseFact]
    public Task AMoveChecksTheTenantAgainAfterItsClose() => TwoCells.RunAsync(async cells =>
    {
        await AssertGoesBackAsync(
            () => cells.AddJobsAsync("cell-a", "mail", "App.Gone"),
            "Cell 'cell-b' does not know these jobs that wait or failed for the tenant: 'App.Gone'.").ConfigureAwait(false);
        await cells.App.ExecuteAsync("delete from framework.jobs; delete from framework.failed_jobs").ConfigureAwait(false);
        await AssertGoesBackAsync(
            () => cells.AskAsync($"grant select on items to {cells.LoginB}"),
            "of the new cell has rights in it already; revoke them").ConfigureAwait(false);

        async Task AssertGoesBackAsync(Func<Task> change, string expected)
        {
            var hold = await cells.Cell.HoldAsync("close tenant").ConfigureAwait(false);
            await using var lifetime = hold.ConfigureAwait(false);
            var moving = cells.MoveAsync("--to=cell-b");
            await CellApp.WaitAsync(cells.Cell.IsHeldAsync).ConfigureAwait(false);
            await change().ConfigureAwait(false);
            await hold.CloseAsync().ConfigureAwait(false);
            var (code, output) = await moving.ConfigureAwait(false);
            Assert.Equal(CommandExitCodes.Failure, code);
            Assert.Contains(expected, output, StringComparison.Ordinal);
            Assert.Contains("Tenant 'acme' did not move, and works again.", output, StringComparison.Ordinal);
            await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
        }
    });

    /// <summary>The keys of the old cell at the switch decide about a later way back, so they may not be older than the last check.</summary>
    [DatabaseFact]
    public Task ARetryDoesNotUseOldKeysAndTellsTheTruthAboutTheOldDatabase() => TwoCells.RunAsync(async cells =>
    {
        await cells.FailAtAsync("close tenant").ConfigureAwait(false);
        await cells.MoveAsync("--to=cell-b").ConfigureAwait(false);
        var id = await cells.Cell.OperationAsync("failed").ConfigureAwait(false);
        await cells.FailAtAsync("nothing").ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.cells set description = jsonb_set(description, '{keys,APP_KEY}', '[\"changed\"]')").ConfigureAwait(false);
        var (_, output) = await cells.Cell.Control.RunAsync("operation:retry", id).ConfigureAwait(false);
        Assert.Contains("The keys of cell 'cell-a' changed since this command started. Run 'tenant:move acme --to=cell-b' again.", output, StringComparison.Ordinal);

        output = await cells.ToAsync("cell-b").ConfigureAwait(false);
        Assert.Contains("'tenant:drop-copy acme' deletes it.", output, StringComparison.Ordinal);
        id = await cells.Cell.LastOperationAsync().ConfigureAwait(false);
        await cells.BackAsync().ConfigureAwait(false);
        await cells.App.ExecuteAsync($"update framework.operations set status = 'failed' where id = '{id}'").ConfigureAwait(false);

        output = await cells.RunAsync("operation:retry", id).ConfigureAwait(false);

        Assert.Contains("Tenant 'acme' already moved at ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("drop-copy", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
    });
}
