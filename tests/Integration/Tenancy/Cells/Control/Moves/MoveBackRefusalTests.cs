using Larasharp.Framework.Console;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>What stops a way back. The tenant works in the new cell, so a refusal must come before its close.</summary>
[Trait("Category", "Integration")]
public sealed class MoveBackRefusalTests(SecondServer second)
{
    private const string State = "select revision, (select count(*) from framework.tenant_moves) from framework.cell_routing";

    [DatabaseFact]
    public Task AWayBackNeedsTheServerAndTheLoginOfTheNewCell() => TwoCells.RunAsync(async cells =>
    {
        var administrator = await second.GetAddressAsync().ConfigureAwait(false);
        var address = new NpgsqlConnectionStringBuilder(administrator);
        var proxy = new StallingProxy(address.Host!, address.Port);
        await using var lifetime = proxy.ConfigureAwait(false);
        await cells.App.ExecuteAsync($"update framework.cells set database_server = '127.0.0.1:{proxy.Port}' where name = 'cell-b'").ConfigureAwait(false);
        cells.App.Set("CONTROL_SERVER_NEW", $"postgresql://{cells.Cell.Operator.Name}:{cells.Cell.Operator.Password}@127.0.0.1:{proxy.Port}");
        await cells.ToAsync("cell-b").ConfigureAwait(false);

        await CellApp.QueryAsync($"revoke {cells.LoginB} from {cells.Cell.Operator.Name}", administrator).ConfigureAwait(false);
        await AssertRefusedAsync(cells, $"The control login may not act for the login '{cells.LoginB}'.").ConfigureAwait(false);
        await CellApp.QueryAsync($"grant {cells.LoginB} to {cells.Cell.Operator.Name} with admin true, inherit true, set true", administrator).ConfigureAwait(false);

        proxy.Refuse(true);
        await AssertRefusedAsync(cells, "A PostgreSQL server does not answer.").ConfigureAwait(false);
        proxy.Refuse(false);
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);

        // The server can also die later, and then nobody can open the tenant before it works again.
        var hold = await cells.Cell.HoldAsync("close database").ConfigureAwait(false);
        await using var holdLifetime = hold.ConfigureAwait(false);
        var moving = cells.MoveAsync("--back", "--discard-changes");
        await CellApp.WaitAsync(cells.Cell.IsHeldAsync).ConfigureAwait(false);
        proxy.Refuse(true);
        await hold.CloseAsync().ConfigureAwait(false);
        Assert.Contains(
            "A PostgreSQL server does not answer. Check the settings DB_* and CONTROL_SERVER_*, and try again. Tenant 'acme' is still closed, because the move could not go back.",
            (await moving.ConfigureAwait(false)).Output,
            StringComparison.Ordinal);
        var id = await cells.Cell.OperationAsync("broken").ConfigureAwait(false);
        Assert.Contains("Tenant 'acme' is still closed", (await cells.Cell.Control.RunAsync("operation:cancel", id).ConfigureAwait(false)).Output, StringComparison.Ordinal);
        proxy.Refuse(false);
        await cells.RunAsync("operation:cancel", id).ConfigureAwait(false);
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);
    }, second);

    /// <summary>The old database can have rows that only a removed key reads, and the way back deletes the newer database.</summary>
    [DatabaseFact]
    public Task AWayBackNeedsTheKeysOfTheOldDatabase() => TwoCells.RunAsync(async cells =>
    {
        await SetKeysAsync("""["same", "old"]""").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);

        await SetKeysAsync("""["new", "same"]""").ConfigureAwait(false);
        await AssertRefusedAsync(
            cells,
            "Cell 'cell-a' does not know 1 of the keys for APP_KEY that it had when the tenant left. The old database can still need it. First add this key there to APP_PREVIOUS_KEYS. Start version 1.0.0 at another address, and switch to it with 'cell:switch'").ConfigureAwait(false);

        await SetKeysAsync("""["new", "same", "old"]""").ConfigureAwait(false);
        var output = await cells.BackAsync().ConfigureAwait(false);
        Assert.DoesNotContain("APP_KEY", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);

        Task SetKeysAsync(string keys) => cells.App.ExecuteAsync($"update framework.cells set description = jsonb_set(description, '{{keys,APP_KEY}}', '{keys}')");
    });

    /// <summary>A retry of a way back that failed must not undo a move that somebody made since then.</summary>
    [DatabaseFact]
    public Task AWayBackBelongsToTheLastMove() => TwoCells.RunAsync(async cells =>
    {
        await cells.App.ExecuteAsync("update framework.cells set version_line = '1.1'").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        await cells.FailAtAsync("close tenant").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, (await cells.MoveAsync("--back", "--discard-changes").ConfigureAwait(false)).Code);
        var id = await cells.Cell.OperationAsync("failed").ConfigureAwait(false);
        await cells.FailAtAsync("nothing").ConfigureAwait(false);
        await cells.ToAsync("cell-a").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);

        var (code, output) = await cells.Cell.Control.RunAsync("operation:retry", id).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("is not the last move of tenant 'acme' any more, so there is no way back from it.", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);
    });

    private static async Task AssertRefusedAsync(TwoCells cells, string expected)
    {
        var before = await cells.App.ExecuteAsync(State).ConfigureAwait(false);
        var (code, output) = await cells.MoveAsync("--back", "--discard-changes").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Equal(before, await cells.App.ExecuteAsync(State).ConfigureAwait(false));
        Assert.Equal(["failed"], await cells.App.ExecuteAsync("select status from framework.operations order by id desc limit 1").ConfigureAwait(false));
    }
}
