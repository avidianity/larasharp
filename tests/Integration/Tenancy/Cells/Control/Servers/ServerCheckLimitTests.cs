using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Integration.Releases;
using Npgsql;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Servers;

/// <summary>What the check says when something keeps it from looking, and about rights that come through a group.</summary>
[Trait("Category", "Integration")]
public sealed class ServerCheckLimitTests
{
    [DatabaseFact]
    public Task ALockHidesOnlyItsOwnDatabase() => ControlledCell.RunAsync(async cell =>
    {
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await cell.CreateCompleteAsync("beta").ConfigureAwait(false);
        await CellApp.QueryAsync("drop table framework.tenant_owner", cell.App.ServerOf(await cell.DatabaseOfAsync("beta").ConfigureAwait(false))).ConfigureAwait(false);
        var locked = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        var holder = new NpgsqlConnection(cell.App.ServerOf(locked));
        await using var lifetime = holder.ConfigureAwait(false);
        await holder.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand("begin; lock table framework.tenant_owner", holder);
        await command.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);

        var output = await FailAsync(cell, 2).ConfigureAwait(false);

        Assert.Contains($"The check of database '{locked}' is not complete, because it waited too long", output, StringComparison.Ordinal);
        Assert.Contains("does not have the mark of tenant 'beta'", output, StringComparison.Ordinal);
    });

    /// <summary>On a busy machine the fast clock can stop the check of the other server too, so the test does not count the problems.</summary>
    [DatabaseFact]
    public Task ASlowServerHasALimit() => ControlledCell.RunAsync(
        async cell =>
        {
            using var silent = new TcpListener(IPAddress.Loopback, 0);
            silent.Start();
            var address = $"127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}";
            await cell.App.ExecuteAsync($"update framework.cells set database_server = '{address}'").ConfigureAwait(false);
            cell.App.Set("CONTROL_SERVER_SILENT", $"postgresql://control:{cell.Operator.Password}@{address}");

            var (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);

            Assert.Equal(CommandExitCodes.Failure, code);
            Assert.True(output.Contains($"The check of server '{address}' is not complete, because it took longer than 2 minutes.", StringComparison.Ordinal), output);
        },
        new FastClock());

    /// <summary>A right through a group counts, but so does an attribute that a member can use with SET ROLE.</summary>
    [DatabaseFact]
    public Task ItFollowsGroups() => ControlledCell.RunAsync(async cell =>
    {
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        var database = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        var group = await CellLogin.CreateAsync(cell.App).ConfigureAwait(false);
        await using var lifetime = group.ConfigureAwait(false);
        await cell.App.ExecuteAsync($"revoke connect, create on database {database} from {cell.Login.Name}; grant connect, create on database {database} to {group.Name}; grant {group.Name} to {cell.Login.Name}").ConfigureAwait(false);
        var (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);

        await cell.App.ExecuteAsync($"alter role {group.Name} createdb").ConfigureAwait(false);

        Assert.Contains($"The login '{cell.Login.Name}' of cell 'cell-a' has one of the attributes", await FailAsync(cell).ConfigureAwait(false), StringComparison.Ordinal);
        // The database would go away with the group, so the right goes first.
        await cell.App.ExecuteAsync($"revoke all on database {database} from {group.Name}").ConfigureAwait(false);
    });

    [DatabaseTheory]
    [InlineData("tenant:create", "take the public rights", "Continue with 'operation:retry {id}', or undo it with 'operation:cancel {id}'.")]
    [InlineData("operation:cancel", "drop database", "is only half undone. Continue with 'operation:cancel {id}'.")]
    public Task ItNamesTheOperationOfAnUnfinishedTenant(string command, string step, string expected) => ControlledCell.RunAsync(async cell =>
    {
        await cell.KillAsync(command == "tenant:create" ? step : "end", "tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);
        var id = await cell.OperationAsync("running").ConfigureAwait(false);
        if (command != "tenant:create")
            await cell.KillAsync(step, command, id).ConfigureAwait(false);

        Assert.Contains(expected.Replace("{id}", id, StringComparison.Ordinal), await FailAsync(cell).ConfigureAwait(false), StringComparison.Ordinal);
    });

    private static async Task<string> FailAsync(ControlledCell cell, int problems = 1)
    {
        var (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.True(output.Contains($"The check found {problems} problems.", StringComparison.Ordinal), output);
        return output;
    }

    /// <summary>Lets every limit pass a hundred times faster.</summary>
    private sealed class FastClock : TimeProvider, IServiceProviderModule
    {
        public void Register(IServiceCollection services) => services.AddSingleton<TimeProvider>(this);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime / 100, period);
    }
}
