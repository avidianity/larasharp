using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

public sealed class ProcessWaitTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [DatabaseFact]
    public Task OnlyARouterThatAnswersIsWaitedFor() => RunAsync(async (app, run, _, output) =>
    {
        var revision = await RaiseAsync(run).ConfigureAwait(false);
        await AddAsync(app, "confirmed", "router", 0, revision).ConfigureAwait(false);
        await AddAsync(app, "silent", "router", 31, null).ConfigureAwait(false);
        Assert.Empty(await WaitAsync().ConfigureAwait(false));

        Assert.Contains("(router on silent) does not answer", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("on confirmed", output.ToString(), StringComparison.Ordinal);

        await AddAsync(app, "old", "router", 0, null).ConfigureAwait(false);
        Assert.Equal("old", Assert.Single(await WaitAsync().ConfigureAwait(false)).Host);

        Task<IReadOnlyList<ProcessRow>> WaitAsync() =>
            ProcessWait.ForRevisionAsync(run, cell: null, revision, TimeSpan.Zero, TimeProvider.System, CellApp.Token);
    });

    [DatabaseFact]
    public Task AProcessThatStillWorksForTheTenantEndsTheWaitAtTheLimit() => RunAsync(async (app, run, cell, output) =>
    {
        var revision = await RaiseAsync(run).ConfigureAwait(false);
        await AddAsync(app, "idle", "serve", 0, revision).ConfigureAwait(false);
        await AddAsync(app, "busy", "queue", 0, revision, Tenant).ConfigureAwait(false);

        var open = await ProcessWait.ForTenantAsync(run, cell, Tenant, revision, TimeSpan.Zero, TimeProvider.System, CellApp.Token).ConfigureAwait(false);

        Assert.Equal("busy", Assert.Single(open).Host);
        Assert.Empty(output.ToString());
        Assert.Empty(await ProcessWait.ForRevisionAsync(run, cell, revision, TimeSpan.Zero, TimeProvider.System, CellApp.Token).ConfigureAwait(false));
    });

    /// <summary>It can still finish work from before, so the limit for the others does not end this wait.</summary>
    [DatabaseFact]
    public Task ASilentProcessIsWaitedForUntilItCountsAsEnded() => RunAsync(async (app, run, cell, output) =>
    {
        var revision = await RaiseAsync(run).ConfigureAwait(false);
        await AddAsync(app, "lost", "serve", 60, null).ConfigureAwait(false);

        var waiting = ProcessWait.ForTenantAsync(run, cell, Tenant, revision, TimeSpan.Zero, TimeProvider.System, CellApp.Token);
        await Task.Delay(TimeSpan.FromSeconds(1.5), CellApp.Token).ConfigureAwait(false);
        Assert.False(waiting.IsCompleted);
        await app.ExecuteAsync("update framework.cell_instances set heartbeat_at = now() - interval '5 minutes'").ConfigureAwait(false);

        Assert.Empty(await waiting.ConfigureAwait(false));
        Assert.Contains("(serve on lost) does not answer, and it now counts as ended", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(3, output.ToString().Split("(serve on lost)").Length);
    });

    private static Task RunAsync(Func<CellApp, OperationRun, Guid, StringWriter, Task> test) => CellApp.RunAsync(async app =>
    {
        await app.AddCellAsync("cell-a").ConfigureAwait(false);
        var cell = new Guid((await app.ExecuteAsync("select id from framework.cells").ConfigureAwait(false)).Single());
        await new ControlApp(app).LockAsync(async session =>
        {
            using var output = new StringWriter();
            await test(app, new OperationRun(Guid.CreateVersion7(), session, new ConsoleOutput(output)), cell, output).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });

    private static Task<Guid> RaiseAsync(OperationRun run) =>
        run.Session.TransactionAsync(() => CellRouting.RaiseAsync(run.Session, CellApp.Token), CellApp.Token);

    private static Task<string[]> AddAsync(CellApp app, string host, string role, int silentSeconds, Guid? seen, params Guid[] busy) => app.ExecuteAsync($"""
        insert into framework.cell_instances (id, cell_id, role, host, version, state, seen_revision, busy, heartbeat_at)
        values (
            gen_random_uuid(), case when '{role}' <> 'router' then (select id from framework.cells) end, '{role}', '{host}', '1', 'running',
            nullif('{seen}', '')::uuid, '{"{"}{string.Join(',', busy)}{"}"}', now() - interval '{silentSeconds} seconds')
        """);
}
