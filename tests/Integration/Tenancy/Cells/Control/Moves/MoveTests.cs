using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>The normal way of a tenant to a new version, and the end of its old database.</summary>
[Trait("Category", "Integration")]
public sealed class MoveTests(SecondServer second)
{
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ATenantMovesWithItsDataAndItsJobs(bool isOtherServer) => TwoCells.RunAsync(async cells =>
    {
        await cells.UpgradeAsync().ConfigureAwait(false);
        await cells.AddJobsAsync("cell-a", "mail").ConfigureAwait(false);
        var old = await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false);

        var moving = cells.ToAsync("cell-b");
        await Task.WhenAny(moving, cells.PrepareAsync()).Unwrap().ConfigureAwait(false);
        var output = await moving.ConfigureAwait(false);

        Assert.Contains("cell:prepare ", output, StringComparison.Ordinal);
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);
        Assert.Equal(["7"], await cells.AskAsync("select price from items").ConfigureAwait(false));
        Assert.Equal(
            ["cell-b:mail", "cell-b:mail"],
            await cells.App.ExecuteAsync("select queue from framework.jobs union all select queue from framework.failed_jobs").ConfigureAwait(false));
        cells.Use("cell-a");
        await cells.App.UseCellAsync("cell-a", (services, _) =>
            Assert.ThrowsAsync<TenantUnavailableException>(() => TenancyWorkspace.InTenantAsync(services, "acme", static _ => Task.CompletedTask))).ConfigureAwait(false);
        cells.Use("cell-b");
        await cells.App.UseQueueAsync("cell-b", async queue => Assert.Equal(["first"], await queue.ItemsOfAsync("acme").ConfigureAwait(false))).ConfigureAwait(false);

        await AssertOldCopyAsync(cells, old).ConfigureAwait(false);
    }, isOtherServer ? second : null);

    /// <summary>The old database stays for 7 days, and only a command deletes it.</summary>
    private static async Task AssertOldCopyAsync(TwoCells cells, string old)
    {
        var (code, output) = await cells.Cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.Contains($"still has the old copy '{old}' of tenant 'acme'", output, StringComparison.Ordinal);
        Assert.Contains("The check found 1 problems.", output, StringComparison.Ordinal);

        await cells.App.ExecuteAsync("update framework.tenant_moves set finished_at = now() - interval '7 days' + interval '1 minute'").ConfigureAwait(false);
        (code, output) = await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"Database '{old}' stays until ", output, StringComparison.Ordinal);
        Assert.Equal(2, (await cells.DatabasesAsync().ConfigureAwait(false)).Length);

        await cells.App.ExecuteAsync("update framework.tenant_moves set finished_at = now() - interval '7 days'").ConfigureAwait(false);
        output = await cells.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false);
        Assert.Equal([await cells.Cell.DatabaseOfAsync("acme").ConfigureAwait(false)], await cells.DatabasesAsync().ConfigureAwait(false));
        await cells.AssertServedByAsync("cell-b", "first").ConfigureAwait(false);
        await cells.RunAsync("server:check").ConfigureAwait(false);
    }
}
