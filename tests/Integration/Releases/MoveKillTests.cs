using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Kills a move before each step on the side where everything goes back.</summary>
[Trait("Category", "Integration")]
public sealed class MoveKillTests
{
    /// <summary>A kill before the close leaves nothing, so then a retry does the whole move. All other ones go back.</summary>
    [DatabaseTheory]
    [InlineData(MoveKill.Retry)]
    [InlineData(MoveKill.Cancel)]
    public Task AKillBeforeTheSwitchGoesBack(string command) => TwoCells.RunAsync(async cells =>
    {
        foreach (var step in MoveSteps.ForwardBeforeSwitch.Skip(command == MoveKill.Retry ? 1 : 0))
            await MoveKill.RecoverAsync(cells, step, command, command == MoveKill.Cancel, "cell-a", MoveKill.There).ConfigureAwait(false);
        Assert.Single(await cells.DatabasesAsync().ConfigureAwait(false));
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        foreach (var step in MoveSteps.BackBeforeSwitch.Skip(command == MoveKill.Retry ? 1 : 0))
            await MoveKill.RecoverAsync(cells, step, command, command == MoveKill.Cancel, "cell-b", MoveKill.Back).ConfigureAwait(false);
        await MoveKill.RecoverAsync(cells, "close tenant", MoveKill.Retry, true, "cell-a", MoveKill.Back).ConfigureAwait(false);
    });
}
