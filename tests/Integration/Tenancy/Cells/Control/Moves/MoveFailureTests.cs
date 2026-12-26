using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>An error in each step. The tenant must always end in exactly one cell with all its data.</summary>
[Trait("Category", "Integration")]
public sealed class MoveFailureTests
{
    [DatabaseFact]
    public Task AnErrorBeforeTheSwitchGoesBackByItself() => TwoCells.RunAsync(async cells =>
    {
        foreach (var step in MoveSteps.ForwardBeforeSwitch)
            await AssertGoesBackAsync(step, "cell-a", "--to=cell-b").ConfigureAwait(false);

        // Somebody drains the new cell while the copy runs.
        await cells.FailAtAsync("nothing").ConfigureAwait(false);
        var hold = await cells.Cell.HoldAsync("give tenant").ConfigureAwait(false);
        await using var lifetime = hold.ConfigureAwait(false);
        var moving = cells.MoveAsync("--to=cell-b");
        await CellApp.WaitAsync(cells.Cell.IsHeldAsync).ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.cells set status = 'draining' where name = 'cell-b'").ConfigureAwait(false);
        await hold.CloseAsync().ConfigureAwait(false);
        Assert.Contains("Cell 'cell-b' is not active any more. Tenant 'acme' did not move, and works again.", (await moving.ConfigureAwait(false)).Output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.cells set status = 'active'").ConfigureAwait(false);

        // The same command starts again with the version and the address that the cell has now.
        await cells.SwitchVersionAsync("cell-b", "1.1.5").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        foreach (var step in MoveSteps.BackBeforeSwitch)
            await AssertGoesBackAsync(step, "cell-b", "--back", "--discard-changes").ConfigureAwait(false);

        async Task AssertGoesBackAsync(string step, string cell, params string[] options)
        {
            await cells.FailAtAsync(step).ConfigureAwait(false);
            var (code, output) = await cells.MoveAsync(options).ConfigureAwait(false);
            Assert.True(code == CommandExitCodes.Failure, step + output);
            Assert.Equal(["failed"], await cells.App.ExecuteAsync("select status from framework.operations order by id desc limit 1").ConfigureAwait(false));
            await cells.AssertServedByAsync(cell, "first").ConfigureAwait(false);
            Assert.Equal(cell == "cell-a" ? 1 : 2, (await cells.DatabasesAsync().ConfigureAwait(false)).Length);
        }
    });

    [DatabaseTheory]
    [InlineData("operation:retry")]
    [InlineData("operation:cancel")]
    public Task AnErrorAfterTheSwitchOnlyGoesForward(string command) => TwoCells.RunAsync(async cells =>
    {
        for (var index = 0; index < MoveSteps.BackAfterSwitch.Length; index++)
        {
            if (index < MoveSteps.ForwardAfterSwitch.Length)
                await AssertGoesForwardAsync(MoveSteps.ForwardAfterSwitch[index], "cell-b", "--to=cell-b").ConfigureAwait(false);
            else
                await cells.ToAsync("cell-b").ConfigureAwait(false);
            await cells.AskAsync("insert into items (id, name) values ('2', 'newer')").ConfigureAwait(false);
            await AssertGoesForwardAsync(MoveSteps.BackAfterSwitch[index], "cell-a", "--back", "--discard-changes").ConfigureAwait(false);
            Assert.Single(await cells.DatabasesAsync().ConfigureAwait(false));
        }

        async Task AssertGoesForwardAsync(string step, string cell, params string[] options)
        {
            await cells.FailAtAsync(step).ConfigureAwait(false);
            var (code, output) = await cells.MoveAsync(options).ConfigureAwait(false);
            Assert.True(code == CommandExitCodes.Failure, step + output);
            // Only the deletion of the newer database is left, so nothing is closed.
            var isLast = step == "delete database";
            var id = await cells.Cell.LastOperationAsync(isLast ? "failed" : "broken").ConfigureAwait(false);
            Assert.Contains(isLast ? $"Delete it with 'operation:retry {id}'." : $"Tenant 'acme' already belongs to cell '{cell}', but perhaps it is still closed. The move only goes forward now, so continue with 'operation:retry {id}'.", output, StringComparison.Ordinal);
            Assert.DoesNotContain("operation:cancel", output, StringComparison.Ordinal);
            await cells.FailAtAsync("nothing").ConfigureAwait(false);

            (code, output) = await cells.Cell.Control.RunAsync(command, id).ConfigureAwait(false);

            Assert.True(code == (command == "operation:retry" ? CommandExitCodes.Success : CommandExitCodes.Failure), step + output);
            if (command == "operation:cancel")
                Assert.Contains($"was already in cell '{cell}', so the move is complete and not cancelled.", output, StringComparison.Ordinal);
            await cells.AssertServedByAsync(cell, "first").ConfigureAwait(false);
        }
    });
}
