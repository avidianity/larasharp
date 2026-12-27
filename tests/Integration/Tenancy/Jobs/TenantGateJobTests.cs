using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Xunit;
using JobCommands = Larasharp.Framework.Queue.Commands.JobCommands;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Runs jobs of tenants that this installation serves, holds, or does not serve.</summary>
[Trait("Category", "Integration")]
public sealed class TenantGateJobTests
{
    private readonly TenantGateModule gate = new();

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    public Task JobOfAHeldTenantWaitsWithoutUsingAnAttempt(string database, string connection) => RunAsync(database, connection, async app =>
    {
        await app.DispatchAsync("bb", new TenantJob { Name = "runs" }).ConfigureAwait(true);
        await app.DispatchAsync("aa", new TenantJob { Name = "waits" }).ConfigureAwait(true);
        await gate.OpenAsync(app.Services, "bb").ConfigureAwait(true);
        await gate.HoldAsync(app.Services, "aa").ConfigureAwait(true);
        for (var round = 0; round < 2; round++)
        {
            await AssertWaitsAsync(app).ConfigureAwait(true);
            await app.AdvanceAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true);
            await gate.MoveAwayAsync(app.Services, "aa").ConfigureAwait(true);
        }

        Assert.Equal(["processed TenantJob", "runs:1"], app.EntriesOf("bb"));
        await gate.OpenAsync(app.Services, "aa").ConfigureAwait(true);
        Assert.Equal(JobOutcome.Succeeded, await app.WorkAsync().ConfigureAwait(true));
        Assert.Equal(["processed TenantJob", "waits:1"], app.EntriesOf("aa"));
    });

    /// <summary>A closed tenant moves too, so its jobs must not fail in the installation that it leaves.</summary>
    [DatabaseTheory, EveryQueue]
    public Task JobOfAClosedAndHeldTenantWaits(string database, string connection) => RunAsync(database, connection, async app =>
    {
        await app.DispatchAsync("aa", new TenantJob { Name = "late" }).ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:close", "aa").ConfigureAwait(true);
        await gate.HoldAsync(app.Services, "aa").ConfigureAwait(true);

        await AssertWaitsAsync(app).ConfigureAwait(true);
    });

    /// <summary>The worker gives the job up, but its code can still write to the tenant.</summary>
    [DatabaseTheory, EveryQueue]
    public Task TimedOutJobIsCountedUntilItsCodeEnds(string database, string connection) => RunAsync(database, connection, async app =>
    {
        await gate.OpenAsync(app.Services, "aa").ConfigureAwait(true);
        await app.InTenantAsync("aa", queue => queue.DispatchAsync(new StubbornJob(), Token)).ConfigureAwait(true);
        var work = app.WorkAsync();
        await app.Journal.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
        app.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(JobOutcome.TimedOut, await work.ConfigureAwait(true));

        await gate.HoldAsync(app.Services, "aa").ConfigureAwait(true);
        Assert.True(await gate.IsBusyAsync(app.Services, "aa").ConfigureAwait(true));
        app.Journal.Never.SetResult();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (await gate.IsBusyAsync(app.Services, "aa").ConfigureAwait(true))
            await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token).ConfigureAwait(true);
    });

    [DatabaseTheory]
    [InlineData("pgsql", "database")]
    public Task RetryOfAFailedJobPassesTheGate(string database, string connection) => RunAsync(database, connection, async app =>
    {
        await app.DispatchAsync("aa", new TenantJob { Name = "again", Failures = 1 }).ConfigureAwait(true);
        Assert.Equal(JobOutcome.Failed, await app.WorkAsync().ConfigureAwait(true));
        await gate.HoldAsync(app.Services, "aa").ConfigureAwait(true);
        var output = new StringWriter();
        await using var lifetime = output.ConfigureAwait(true);

        Assert.Equal(1, await JobCommands.RetryAsync(app.Queue, ["all"], output, output, Token).ConfigureAwait(true));
        Assert.Contains(": Tenant 'aa' takes no work at the moment. Try again soon.", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.Single(await app.Queue.Failed.ListAsync(null, Token).ConfigureAwait(true));

        await gate.OpenAsync(app.Services, "aa").ConfigureAwait(true);
        Assert.Equal(0, await JobCommands.RetryAsync(app.Queue, ["all"], output, output, Token).ConfigureAwait(true));
        Assert.Empty(await app.Queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.Succeeded, await app.WorkAsync().ConfigureAwait(true));
    });

    [Fact]
    public Task LoopOverAllTenantsCannotLeaveTheInstallation() => RunAsync("sqlite", "sync", async app =>
    {
        await gate.OpenAsync(app.Services, "aa").ConfigureAwait(true);
        List<string> ran = [];
        List<string> refused = [];
        var tenancy = app.Services.GetRequiredService<ITenancy>();
        foreach (var tenant in await app.Services.GetRequiredService<ITenantStore>().ListAsync(Token).ConfigureAwait(true))
        {
            try
            {
                await tenancy.RunAsync(tenant, _ => Task.CompletedTask).ConfigureAwait(true);
                ran.Add(tenant.Code);
            }
            catch (TenantUnavailableException error)
            {
                refused.Add(error.Message);
            }
        }

        Assert.Equal(["aa"], ran);
        Assert.Equal(["Another installation works for tenant 'bb'."], refused);
    });

    /// <summary>The worker finds nothing that it can run for the tenant, and its job is still in the queue.</summary>
    private static async Task AssertWaitsAsync(TenantQueue app)
    {
        await app.DrainAsync().ConfigureAwait(false);
        Assert.Empty(app.EntriesOf("aa"));
        Assert.Equal(1, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(false));
    }

    private Task RunAsync(string database, string connection, Func<TenantQueue, Task> test) =>
        TenantQueue.RunAsync(database, connection, test, gate);
}
