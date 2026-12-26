using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>The end of the old databases after more than one move.</summary>
[Trait("Category", "Integration")]
public sealed class DropCopyTests
{
    [DatabaseFact]
    public Task OnlyTheDatabaseInUseSurvives() => TwoCells.RunAsync(async cells =>
    {
        // With equal versions a tenant can also move forward to its first cell, which makes a third database.
        await cells.App.ExecuteAsync("update framework.cells set version_line = '1.1'").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.tenant_moves set finished_at = now() - interval '8 days'").ConfigureAwait(false);
        await cells.ToAsync("cell-a").ConfigureAwait(false);
        Assert.Equal(3, (await cells.DatabasesAsync().ConfigureAwait(false)).Length);

        // The tenant works all the time, so an error stops no other operation.
        await cells.FailAtAsync("delete database").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, (await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false)).Code);
        var id = await cells.Cell.OperationAsync("failed").ConfigureAwait(false);
        await cells.FailAtAsync("nothing").ConfigureAwait(false);
        await cells.RunAsync("operation:cancel", id).ConfigureAwait(false);
        Assert.Equal(3, (await cells.DatabasesAsync().ConfigureAwait(false)).Length);

        // Only the first move is old enough.
        var output = await cells.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);
        Assert.Contains(" stays until ", output, StringComparison.Ordinal);
        Assert.Equal(2, (await cells.DatabasesAsync().ConfigureAwait(false)).Length);
        await cells.App.ExecuteAsync("update framework.tenant_moves set finished_at = now() - interval '8 days'").ConfigureAwait(false);
        await cells.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);

        Assert.Equal([await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false)], await cells.DatabasesAsync().ConfigureAwait(false));
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
    });
}
