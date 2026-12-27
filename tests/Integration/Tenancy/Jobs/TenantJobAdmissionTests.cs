using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Runs jobs of tenants that are paused, closed, or gone.</summary>
[Trait("Category", "Integration")]
public sealed class TenantJobAdmissionTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    public Task JobOfAPausedTenantWaitsWithoutUsingAnAttempt(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        await app.DispatchAsync("aa", new TenantJob { Name = "waits" }).ConfigureAwait(true);
        await app.DispatchAsync("bb", new TenantJob { Name = "runs" }).ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(true);

        for (var round = 0; round < 3; round++)
        {
            await app.DrainAsync().ConfigureAwait(true);
            Assert.Empty(app.EntriesOf("aa"));
            Assert.Equal(1, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            await app.AdvanceAsync(Wait - TimeSpan.FromSeconds(1)).ConfigureAwait(true);
            Assert.Equal(JobOutcome.None, await app.WorkAsync().ConfigureAwait(true));
            await app.AdvanceAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        }

        Assert.Equal(["processed TenantJob", "runs:1"], app.EntriesOf("bb"));
        await app.Workspace.RunAsync("tenant:resume", "aa").ConfigureAwait(true);
        Assert.Equal(JobOutcome.Succeeded, await app.WorkAsync().ConfigureAwait(true));
        Assert.Equal(["processed TenantJob", "waits:1"], app.EntriesOf("aa"));
        Assert.Equal(0, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [DatabaseTheory, EveryQueue]
    public Task JobOfAClosedTenantFailsInTheTenant(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        await app.DispatchAsync("aa", new TenantJob { Name = "late", MaxTries = 5 }).ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:close", "aa").ConfigureAwait(true);

        Assert.Equal(JobOutcome.Failed, await app.WorkAsync().ConfigureAwait(true));

        Assert.Equal(["failed late", "reported The job belongs to tenant 'aa', which is closed."], app.EntriesOf("aa"));
        Assert.Equal(0, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        if (database == "pgsql")
        {
            var failed = Assert.Single(await app.Queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
            Assert.Contains("which is closed", failed.Exception, StringComparison.Ordinal);
            Assert.NotNull(failed.Payload.Isolation);
        }
    });

    [DatabaseTheory, EveryQueue]
    public Task JobOfAnUnknownTenantFailsWithoutRunningItsCode(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        var unknown = Guid.NewGuid().ToString();
        foreach (var isolation in new[] { unknown, "not an id" })
        {
            await app.DispatchAsync("aa", new TenantJob { Name = "lost" }).ConfigureAwait(true);
            var driver = app.Queue.Connection(null).Driver;
            var stored = await driver.PopAsync(["default"], TimeSpan.FromMinutes(5), Token).ConfigureAwait(true);
            await driver.DeleteAsync(stored!, Token).ConfigureAwait(true);
            await driver.PushAsync(stored!.Payload with { Attempts = 0, Isolation = isolation }, TimeSpan.Zero, Token).ConfigureAwait(true);
            Assert.Equal(JobOutcome.Failed, await app.WorkAsync().ConfigureAwait(true));
        }

        Assert.Equal(
            [$"reported The job belongs to tenant '{unknown}', which does not exist.", "reported The job belongs to tenant 'not an id', which does not exist."],
            app.EntriesOf("central").Order(StringComparer.Ordinal));
        Assert.Equal(2, app.Journal.Entries.Count);
    });

    [Fact]
    public Task SyncJobOfAPausedOrClosedTenantThrows() => TenantQueue.RunAsync("sqlite", "sync", async app =>
    {
        await app.DispatchAsync("aa", new TenantJob { Name = "now" }).ConfigureAwait(true);
        Assert.Equal(["now:1", "processed TenantJob"], app.EntriesOf("aa"));

        await app.Workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(true);
        var paused = await Assert.ThrowsAsync<TenantUnavailableException>(() => app.DispatchAsync("aa", new TenantJob { Name = "now" })).ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:close", "aa").ConfigureAwait(true);
        var closed = await Assert.ThrowsAsync<TenantUnavailableException>(() => app.DispatchAsync("aa", new TenantJob { Name = "now" })).ConfigureAwait(true);

        Assert.Equal("The job belongs to tenant 'aa', which is paused.", paused.Message);
        Assert.Equal("The job belongs to tenant 'aa', which is closed.", closed.Message);
        Assert.Equal(["now"], await app.ItemsOfAsync("aa").ConfigureAwait(true));
    });
}
