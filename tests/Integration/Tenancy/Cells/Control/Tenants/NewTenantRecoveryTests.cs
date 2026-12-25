using Larasharp.Framework.Console;
using Larasharp.Tests.Integration.Releases;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Tenants;

/// <summary>Whatever ends a creation, no tenant looks healthy, and the operator can go on or go back.</summary>
[Trait("Category", "Integration")]
public sealed class NewTenantRecoveryTests
{
    private const string Status = "select status from framework.tenants where code = 'acme'";

    /// <summary>Each value is the step before which the process dies.</summary>
    [DatabaseTheory]
    [InlineData("assign", 0)]
    [InlineData("create database", 1)]
    [InlineData("take the public rights", 1)]
    [InlineData("give database", 1)]
    [InlineData("end", 1)]
    public Task AKilledCreationGoesOnOrBack(string step, int tenants) => ControlledCell.RunAsync(async cell =>
    {
        await cell.KillAsync(step, "tenant:create", "acme", "--cell=cell-a", "--hostname=acme.example").ConfigureAwait(false);
        Assert.Equal(Enumerable.Repeat("provisioning", tenants), await cell.App.ExecuteAsync(Status).ConfigureAwait(false));
        if (step != "end" && tenants > 0)
        {
            Assert.NotEqual(0, (await cell.App.Workspace.TryRunAsync("tenant:create", "acme").ConfigureAwait(false)).ExitCode);
            Assert.Equal(["provisioning"], await cell.App.ExecuteAsync(Status).ConfigureAwait(false));
        }

        var id = await cell.OperationAsync("running").ConfigureAwait(false);
        var (code, output) = await cell.Control.RunAsync("operation:cancel", id).ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);
        await AssertNothingIsLeftAsync(cell).ConfigureAwait(false);

        // The same command runs the cancelled operation again, so its id comes a second time.
        await cell.KillAsync(step, "tenant:create", "acme", "--cell=cell-a", "--hostname=acme.example").ConfigureAwait(false);
        (code, output) = await cell.Control.RunAsync("operation:retry", id).ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);
        Assert.Equal([await cell.DatabaseOfAsync("acme").ConfigureAwait(false)], await cell.DatabasesAsync("acme").ConfigureAwait(false));
        await cell.App.Workspace.RunAsync("tenant:create", "acme").ConfigureAwait(false);
        Assert.Equal(["active"], await cell.App.ExecuteAsync(Status).ConfigureAwait(false));
    });

    [DatabaseTheory]
    [InlineData("take tenant")]
    [InlineData("drop database")]
    [InlineData("delete tenant")]
    [InlineData("end")]
    public Task AKilledCancellationGoesOn(string step) => ControlledCell.RunAsync(async cell =>
    {
        await cell.KillAsync("end", "tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);
        var id = await cell.OperationAsync("running").ConfigureAwait(false);
        await cell.KillAsync(step, "operation:cancel", id).ConfigureAwait(false);
        Assert.DoesNotContain("active", await cell.App.ExecuteAsync(Status).ConfigureAwait(false));

        var (code, output) = await cell.Control.RunAsync("operation:cancel", id).ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Success, output);
        await AssertNothingIsLeftAsync(cell).ConfigureAwait(false);
        (code, output) = await cell.CreateAsync("acme").ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);
    });

    /// <summary>The operator can change their mind while the undo is broken. It must then end the undo before it starts anew.</summary>
    [DatabaseTheory]
    [InlineData("drop database")]
    [InlineData("delete tenant")]
    public Task ABrokenCancellationCanTurnAround(string step) => ControlledCell.RunAsync(async cell =>
    {
        await cell.KillAsync("end", "tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);
        var id = await cell.OperationAsync("running").ConfigureAwait(false);
        var first = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await cell.KillAsync(step, "operation:cancel", id).ConfigureAwait(false);
        await cell.App.ExecuteAsync("update framework.operations set status = 'broken', finished_at = now()").ConfigureAwait(false);

        var (code, output) = await cell.Control.RunAsync("operation:retry", id).ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Success, output);
        var second = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        Assert.NotEqual(first, second);
        Assert.Equal([second], await cell.DatabasesAsync("acme").ConfigureAwait(false));
        await cell.App.Workspace.RunAsync("tenant:create", "acme").ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task AFinishedTenantCannotBeUndone() => ControlledCell.RunAsync(async cell =>
    {
        await cell.KillAsync("end", "tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);
        await cell.App.Workspace.RunAsync("tenant:create", "acme").ConfigureAwait(false);
        var id = await cell.OperationAsync("running").ConfigureAwait(false);

        var (code, output) = await cell.Control.RunAsync("operation:cancel", id).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"'operation:retry {id}'", output, StringComparison.Ordinal);
        (code, output) = await cell.Control.RunAsync("operation:retry", id).ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Contains("is already active", output, StringComparison.Ordinal);
        Assert.Equal(["active"], await cell.App.ExecuteAsync(Status).ConfigureAwait(false));
        Assert.Single(await cell.DatabasesAsync("acme").ConfigureAwait(false));
    });

    /// <summary>Another program can use the empty database before the mark of the tenant is in it.</summary>
    [DatabaseTheory]
    [InlineData("operation:cancel")]
    [InlineData("operation:retry")]
    public Task DataOfSomebodyElseStays(string command) => ControlledCell.RunAsync(async cell =>
    {
        await cell.KillAsync("give database", "tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);
        var database = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await CellApp.QueryAsync("create table precious (id integer)", cell.App.ServerOf(database)).ConfigureAwait(false);

        var (code, output) = await cell.Control.RunAsync(command, await cell.OperationAsync("running").ConfigureAwait(false)).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("does not belong to tenant 'acme'", output, StringComparison.Ordinal);
        Assert.Equal(["precious"], await CellApp.QueryAsync("select relname from pg_class where relname = 'precious'", cell.App.ServerOf(database)).ConfigureAwait(false));
        Assert.Equal(["provisioning"], await cell.App.ExecuteAsync(Status).ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task ALostServerLeavesAnOperationToContinue() => ControlledCell.RunAsync(async cell =>
    {
        Task<(int Code, string Output)> running;
        await using ((await cell.HoldAsync("give database").ConfigureAwait(false)).ConfigureAwait(false))
        {
            running = cell.CreateAsync("acme");
            await CellApp.WaitAsync(cell.IsHeldAsync).ConfigureAwait(false);
            cell.Proxy.Refuse(true);
        }

        var (code, output) = await running.ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("does not answer", output, StringComparison.Ordinal);
        Assert.Equal(CommandExitCodes.Failure, (await cell.CreateAsync("other").ConfigureAwait(false)).Code);
        cell.Proxy.Refuse(false);
        Assert.Equal(CommandExitCodes.Success, (await cell.CreateAsync("acme").ConfigureAwait(false)).Code);
        await cell.App.Workspace.RunAsync("tenant:create", "acme").ConfigureAwait(false);
    });

    /// <summary>On some systems a connection that the server closes while it opens is a plain socket error.</summary>
    [DatabaseFact]
    public Task ASocketErrorDuringTheCheckLeavesNothing() => ControlledCell.RunAsync(
        async cell =>
        {
            var (code, output) = await cell.CreateAsync("acme").ConfigureAwait(false);

            Assert.Equal(CommandExitCodes.Failure, code);
            Assert.Contains("does not answer", output, StringComparison.Ordinal);
            Assert.Equal(["failed"], await cell.App.ExecuteAsync("select status from framework.operations").ConfigureAwait(false));
            Assert.Empty(await cell.App.ExecuteAsync(Status).ConfigureAwait(false));
            Assert.Equal(CommandExitCodes.Success, (await cell.CreateAsync("acme").ConfigureAwait(false)).Code);
        },
        new ClosedOpenings(1, isCentral: false));

    private static async Task AssertNothingIsLeftAsync(ControlledCell cell)
    {
        Assert.Empty(await cell.App.ExecuteAsync("select code from framework.tenants").ConfigureAwait(false));
        Assert.Empty(await cell.App.ExecuteAsync("select hostname from framework.tenant_hostnames").ConfigureAwait(false));
        Assert.Empty(await cell.DatabasesAsync("acme").ConfigureAwait(false));
        Assert.Equal(["cancelled"], await cell.App.ExecuteAsync("select status from framework.operations").ConfigureAwait(false));
    }
}
