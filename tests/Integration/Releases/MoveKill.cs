using Larasharp.Framework.Console;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Kills a real control process before a step of a move, and then lets the operator go on or give up.</summary>
internal static class MoveKill
{
    internal const string Retry = "operation:retry";
    internal const string Cancel = "operation:cancel";
    internal static readonly string[] There = ["tenant:move", "acme", "--to=cell-b"];
    internal static readonly string[] Back = ["tenant:move", "acme", "--back", "--discard-changes"];

    /// <summary>Proves that exactly one cell serves the tenant afterwards.</summary>
    internal static async Task RecoverAsync(TwoCells cells, string step, string command, bool succeeds, string cell, string[] move)
    {
        await cells.Cell.KillAsync(step, move).ConfigureAwait(false);
        var id = await cells.Cell.OperationAsync("running").ConfigureAwait(false);

        var (code, output) = await cells.Cell.Control.RunAsync(command, id).ConfigureAwait(false);

        Assert.True(code == (succeeds ? CommandExitCodes.Success : CommandExitCodes.Failure), $"{step}: {output}");
        await cells.AssertServedByAsync(cell, "first").ConfigureAwait(false);
        Assert.Empty(await cells.App.ExecuteAsync("select 1 from framework.operations where status in ('running', 'broken')").ConfigureAwait(false));
    }
}
