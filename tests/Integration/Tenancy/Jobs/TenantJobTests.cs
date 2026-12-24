using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Runs work of two tenants through one worker, on every queue that an application can have.</summary>
[Trait("Category", "Integration")]
public sealed class TenantJobTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    public Task JobsAndChainsRunInTheTenantThatDispatchedThem(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        foreach (var code in Codes)
        {
            await app.DispatchAsync(code, new TenantJob { Name = "same", Unique = "1" }, new TenantJob { Name = "same", Unique = "1" }).ConfigureAwait(true);
            await app.InTenantAsync(code, queue => queue.ChainAsync(
                [new TenantJob { Name = "first" }, new TenantJob { Name = "second", Failures = 1 }], new DispatchOptions(), new TenantJob { Name = "caught" }, Token)).ConfigureAwait(true);
        }

        await app.Queue.DispatchAsync(new TenantJob { Name = "global" }, Token).ConfigureAwait(true);
        await app.DrainAsync().ConfigureAwait(true);

        foreach (var code in Codes)
        {
            Assert.Equal(
                ["caught:1", "failed second", "first:1", "processed TenantJob", "processed TenantJob", "processed TenantJob", "reported second broke", "same:1", "second:1"],
                app.EntriesOf(code));
            Assert.Equal(["caught", "first", "same", "second"], await app.ItemsOfAsync(code).ConfigureAwait(true));
        }

        Assert.Equal(["global:1", "processed TenantJob"], app.EntriesOf("central"));
    });

    [DatabaseTheory]
    [InlineData("database")]
    [InlineData("redis")]
    public Task BatchCallbacksRunInTheTenantThatDispatchedThem(string connection) => TenantQueue.RunAsync("pgsql", connection, async app =>
    {
        foreach (var code in Codes)
        {
            await app.InTenantAsync(code, async queue =>
            {
                await queue.BatchAsync(new BatchDispatch("good", [new TenantJob { Name = "one" }, new TenantJob { Name = "two" }])
                {
                    Then = new TenantJob { Name = "then" },
                    Finally = new TenantJob { Name = "finally" },
                }, new DispatchOptions(), Token).ConfigureAwait(true);
                await queue.BatchAsync(new BatchDispatch("bad", [new TenantJob { Name = "bad", Failures = 1 }])
                {
                    Catch = new TenantJob { Name = "catch" },
                }, new DispatchOptions(), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }

        await app.DrainAsync().ConfigureAwait(true);

        foreach (var code in Codes)
            Assert.Equal(["bad", "catch", "finally", "one", "then", "two"], await app.ItemsOfAsync(code).ConfigureAwait(true));
        Assert.Empty(app.EntriesOf("central"));
        Assert.Empty(app.EntriesOf("logs differ"));
    });

    [DatabaseTheory]
    [InlineData("database")]
    [InlineData("redis")]
    public Task RetriesAndQueueRetryStayInTheTenant(string connection) => TenantQueue.RunAsync("pgsql", connection, async app =>
    {
        foreach (var code in Codes)
            await app.DispatchAsync(code, new TenantJob { Name = "flaky", Failures = 2, MaxTries = 2 }).ConfigureAwait(true);
        await app.DrainAsync().ConfigureAwait(true);
        foreach (var code in Codes)
            Assert.Equal(["failed flaky", "flaky:1", "flaky:2", "reported flaky broke"], app.EntriesOf(code));

        Assert.Equal(0, await JobCommands.RetryAsync(app.Queue, ["all"], TextWriter.Null, TextWriter.Null, Token).ConfigureAwait(true));
        await app.DrainAsync().ConfigureAwait(true);

        foreach (var code in Codes)
        {
            Assert.Equal(["failed flaky", "flaky:1", "flaky:1", "flaky:2", "processed TenantJob", "reported flaky broke"], app.EntriesOf(code));
            Assert.Equal(["flaky", "flaky", "flaky"], await app.ItemsOfAsync(code).ConfigureAwait(true));
        }

        Assert.Equal(6 + 6, app.Journal.Entries.Count);
    });

    [DatabaseTheory, EveryQueue]
    public Task TimeoutIsHandledInTheTenant(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        await app.DispatchAsync("aa", new TenantJob { Name = "slow", Hangs = true }).ConfigureAwait(true);
        var work = app.WorkAsync();
        await app.Journal.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
        app.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(JobOutcome.TimedOut, await work.ConfigureAwait(true));
        Assert.Contains("failed slow", app.EntriesOf("aa"));
        Assert.Contains(app.EntriesOf("aa"), static entry => entry.EndsWith("TenantJob has timed out.", StringComparison.Ordinal));
        Assert.Empty(app.EntriesOf("central"));
    });

    [DatabaseTheory, EveryQueue]
    public Task ListenersNotificationsAndMailRunInTheTenant(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        foreach (var code in Codes)
        {
            await TenancyWorkspace.InTenantAsync(app.Services, code, async services =>
            {
                await services.GetRequiredService<IEventDispatcher>().DispatchAsync(new TenantEvent(code), Token).ConfigureAwait(true);
                await services.GetRequiredService<INotifier>().SendAsync(new Recipient("1") { Email = "user@example.com" }, new TenantNotice(), Token).ConfigureAwait(true);
                await services.GetRequiredService<IMailManager>().QueueAsync(new Email("user@example.com", "Hello", "Body"), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }

        await app.DrainAsync().ConfigureAwait(true);

        foreach (var code in Codes)
        {
            Assert.Equal(["listener " + code, "processed QueuedListenerJob", "processed SendEmailJob", "processed SendNotificationJob"], app.EntriesOf(code));
            Assert.Equal([code], await app.ItemsOfAsync(code).ConfigureAwait(true));
        }

        Assert.Equal(8, app.Journal.Entries.Count);
    });

    [DatabaseTheory, EveryQueue]
    public Task ClearedLogContextAndForeignTransactionKeepTheTenant(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        await TenancyWorkspace.InTenantAsync(app.Services, "aa", async services =>
        {
            services.GetRequiredService<IContextRepository>().Flush();
            await services.GetRequiredService<QueueManager>().DispatchAsync(new TenantJob { Name = "cleared" }, Token).ConfigureAwait(true);
            await services.GetRequiredService<IDatabaseConnection>().TransactionAsync(
                async _ =>
                {
                    await app.DispatchAsync("bb", new TenantJob { Name = "from aa" }).ConfigureAwait(true);
                    await services.GetRequiredService<ITenancy>().RunCentralAsync(central =>
                        central.GetRequiredService<QueueManager>().DispatchAsync(new TenantJob { Name = "from aa" }, Token)).ConfigureAwait(true);
                    Assert.Equal(1, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(true));
                },
                cancellationToken: Token).ConfigureAwait(true);
        }).ConfigureAwait(true);

        Assert.Equal(3, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        await app.DrainAsync().ConfigureAwait(true);

        Assert.Equal(["cleared:1", "processed TenantJob"], app.EntriesOf("aa"));
        Assert.Equal(["from aa:1", "processed TenantJob"], app.EntriesOf("bb"));
        Assert.Equal(["from aa:1", "processed TenantJob"], app.EntriesOf("central"));
    });
}
