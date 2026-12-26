using Larasharp.Framework.Console;
using System.Globalization;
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

    /// <summary>The copy on a dead server is not gone, so the command must report it and still delete the others.</summary>
    [DatabaseFact]
    public Task AServerThatDoesNotAnswerIsReported() => TwoCells.RunAsync(async cells =>
    {
        var address = cells.ServerB.Split(':');
        var proxy = new StallingProxy(address[0], int.Parse(address[1], CultureInfo.InvariantCulture));
        await using var lifetime = proxy.ConfigureAwait(false);
        await cells.App.ExecuteAsync($"update framework.cells set version_line = '1.1', database_server = case name when 'cell-b' then '127.0.0.1:{proxy.Port}' else database_server end").ConfigureAwait(false);
        cells.App.Set("CONTROL_SERVER_NEW", $"postgresql://{cells.Cell.Operator.Name}:{cells.Cell.Operator.Password}@127.0.0.1:{proxy.Port}");
        var first = await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        var second = await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await cells.ToAsync("cell-a").ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.tenant_moves set finished_at = now() - interval '8 days'").ConfigureAwait(false);

        proxy.Refuse(true);
        var (code, output) = await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"Database '{second}' is not deleted: A PostgreSQL server does not answer.", output, StringComparison.Ordinal);
        var left = await cells.DatabasesAsync().ConfigureAwait(false);
        Assert.DoesNotContain(first, left);
        Assert.Contains(second, left);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
    });

    /// <summary>After a way back the first database is in use again, and later it can become an old one a second time.</summary>
    [DatabaseFact]
    public Task ADatabaseBelongsToTheLastMoveAwayFromIt() => TwoCells.RunAsync(async cells =>
    {
        const string Age = "update framework.tenant_moves set finished_at = finished_at - interval '8 days' where state = 'done'";
        await cells.App.ExecuteAsync("update framework.cells set version_line = '1.1'").ConfigureAwait(false);
        var first = await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        await cells.App.ExecuteAsync(Age).ConfigureAwait(false);
        await cells.FailAtAsync("delete database").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, (await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false)).Code);
        var late = await cells.Cell.OperationAsync("failed").ConfigureAwait(false);
        await cells.FailAtAsync("nothing").ConfigureAwait(false);
        await cells.BackAsync().ConfigureAwait(false);

        // The tenant uses this database again, so a retry of the old command must not delete it.
        var (code, output) = await cells.Cell.Control.RunAsync("operation:retry", late).ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"Database '{first}' is not deleted: ", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);

        await cells.ToAsync("cell-b").ConfigureAwait(false);
        (_, output) = await cells.Cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.Contains($"still has the old copy '{first}' of tenant 'acme'", output, StringComparison.Ordinal);
        Assert.Contains("The check found 1 problems.", output, StringComparison.Ordinal);
        (code, output) = await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"Database '{first}' stays until ", output, StringComparison.Ordinal);
        Assert.Contains("has no old database that can be deleted now", output, StringComparison.Ordinal);
        Assert.Contains(first, await cells.DatabasesAsync().ConfigureAwait(false));

        // One database that somebody opened by hand does not keep the other one.
        var second = await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await cells.ToAsync("cell-a").ConfigureAwait(false);
        await cells.App.ExecuteAsync(Age).ConfigureAwait(false);
        await cells.App.ExecuteAsync($"comment on database {second} is null").ConfigureAwait(false);
        (code, output) = await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"Database '{second}' is not deleted: This move did not close database '{second}', so it stays.", output, StringComparison.Ordinal);
        Assert.Equal(1, output.Split($"delete database '{first}'").Length - 1);
        Assert.DoesNotContain(first, await cells.DatabasesAsync().ConfigureAwait(false));
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
    });
}
