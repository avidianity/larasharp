using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Kills a move before each step after the switch, from where it only goes forward.</summary>
[Trait("Category", "Integration")]
public sealed class SwitchedMoveKillTests
{
    [DatabaseTheory]
    [InlineData(MoveKill.Retry)]
    [InlineData(MoveKill.Cancel)]
    public Task AKillAfterTheSwitchGoesForward(string command) => TwoCells.RunAsync(async cells =>
    {
        string[] steps = [.. MoveSteps.BackAfterSwitch, "end"];
        foreach (var step in steps)
        {
            if (step == "delete database")
                await cells.ToAsync("cell-b").ConfigureAwait(false);
            else
                await MoveKill.RecoverAsync(cells, step, command, command == MoveKill.Retry, "cell-b", MoveKill.There).ConfigureAwait(false);
            await cells.AskAsync("insert into items (id, name) values ('2', 'newer')").ConfigureAwait(false);
            await MoveKill.RecoverAsync(cells, step, command, command == MoveKill.Retry, "cell-a", MoveKill.Back).ConfigureAwait(false);
            Assert.Single(await cells.DatabasesAsync().ConfigureAwait(false));
        }
    });
}
