using Larasharp.Framework.Console;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>The way back to the old version and the old data, between two servers.</summary>
[Trait("Category", "Integration")]
public sealed class MoveBackTests(SecondServer second)
{
    [DatabaseFact]
    public Task AWayBackLosesTheChangesButNoRevokedToken() => TwoCells.RunAsync(async cells =>
    {
        var old = await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await cells.AddJobsAsync("cell-a", "before").ConfigureAwait(false);
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        await cells.AskAsync("insert into items (id, name) values ('2', 'newer'); insert into framework.revoked_tokens values ('stolen', now() + interval '1 day')").ConfigureAwait(false);
        await cells.AddJobsAsync("cell-b", "after").ConfigureAwait(false);

        var (code, output) = await cells.MoveAsync("--back").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Invalid, code);
        var time = (await cells.App.ExecuteAsync("select to_char(switched_at at time zone 'UTC', 'YYYY-MM-DD HH24:MI:SS \"UTC\"') from framework.tenant_moves").ConfigureAwait(false)).Single();
        Assert.Contains($"Tenant 'acme' left cell 'cell-a' at {time}. The way back deletes every change of its data since then. Add --discard-changes", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-b", "first", "newer").ConfigureAwait(false);

        // The old cell gets a version with a new migration, which does not reach the closed database.
        await cells.UpgradeAsync("cell-a").ConfigureAwait(false);
        await cells.SwitchVersionAsync("cell-a", "1.0.1").ConfigureAwait(false);

        output = await cells.BackAsync().ConfigureAwait(false);

        Assert.Contains($"Database '{old}' does not have 1 of the migrations of version 1.0.1 in cell 'cell-a'. Run 'tenant:migrate --tenant=acme' in this cell as soon as the tenant is open.", output, StringComparison.Ordinal);
        cells.Use("cell-a");
        await cells.App.Workspace.RunAsync("tenant:migrate", "--tenant=acme").ConfigureAwait(false);
        Assert.Equal(["7"], await cells.AskAsync("select price from items").ConfigureAwait(false));
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
        Assert.Equal([old], await cells.DatabasesAsync().ConfigureAwait(false));
        Assert.Equal(["stolen"], await cells.AskAsync("select token_id from framework.revoked_tokens").ConfigureAwait(false));
        Assert.Equal(["cell-a:before"], await cells.App.ExecuteAsync("select queue from framework.jobs").ConfigureAwait(false));
        Assert.Equal(
            ["cell-a:after Tenant 'acme' went back to cell 'cell-a'. By the clock of the computer that made this job in cell 'cell-b', it is newer than the move, so it did not run. An older job can be here too when that clock was wrong. 'queue:retry' runs it.", "cell-a:after old", "cell-a:before old"],
            await cells.App.ExecuteAsync("select queue || ' ' || exception from framework.failed_jobs order by queue, length(exception) desc").ConfigureAwait(false));
        await cells.RunAsync("server:check").ConfigureAwait(false);

        (code, output) = await cells.MoveAsync("--back", "--discard-changes").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("The last move of tenant 'acme' was already a way back, at ", output, StringComparison.Ordinal);
        Assert.Contains("has no old database that can be deleted now", (await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false)).Output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
    }, second);

    /// <summary>The old database is the only way back, and another cell may have taken the role of the old one.</summary>
    [DatabaseFact]
    public Task AWayBackNeedsItsOldDatabaseAndItsOldCell() => TwoCells.RunAsync(async cells =>
    {
        await cells.ToAsync("cell-b").ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.cells set status = 'draining' where name = 'cell-a'").ConfigureAwait(false);
        await AssertRefusedAsync("Cell 'cell-a' is draining, and only an active cell takes tenants.").ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.cells set status = 'active'").ConfigureAwait(false);

        // The new version does not need to work, because that is the reason for the way back. So only the database stops it here.
        await cells.App.ExecuteAsync("delete from framework.cell_instances where cell_id = (select id from framework.cells where name = 'cell-b')").ConfigureAwait(false);
        await cells.App.ExecuteAsync("update framework.tenant_moves set finished_at = now() - interval '8 days'").ConfigureAwait(false);
        await cells.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);
        await AssertRefusedAsync("does not exist any more, so there is no way back.").ConfigureAwait(false);
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);

        async Task AssertRefusedAsync(string expected)
        {
            var (code, output) = await cells.MoveAsync("--back", "--discard-changes").ConfigureAwait(false);
            Assert.Equal(CommandExitCodes.Failure, code);
            Assert.Contains(expected, output, StringComparison.Ordinal);
        }
    });
}
