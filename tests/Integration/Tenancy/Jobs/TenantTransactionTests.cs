using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Starts work of one tenant inside the open transaction of another tenant or of the central application.</summary>
[Trait("Category", "Integration")]
public sealed class TenantTransactionTests
{
    private const string Central = "central";
    private static readonly Recipient User = new("1") { Email = "user@example.com" };

    private static readonly (string Outer, string Inner, bool Commits)[] Cases =
    [
        ("aa", "bb", true), ("bb", "aa", true), ("aa", Central, true), (Central, "aa", true),
        ("aa", "bb", false), ("bb", "aa", false), ("aa", Central, false), (Central, "aa", false),
    ];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    public Task WorkOfAnotherScopeNeverWaitsForTheTransaction(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        foreach (var (outer, inner, commits) in Cases)
        {
            var name = $"{outer} {inner} {commits}";
            await RunInTransactionAsync(app, outer, commits, async services =>
            {
                await StartAsync(services, "own " + name, database).ConfigureAwait(true);
                var waiting = await SizeAsync(app).ConfigureAwait(true);
                await InScopeAsync(app, inner, nested => StartAsync(nested, name, database)).ConfigureAwait(true);
                Assert.Contains("committed " + name, app.EntriesOf(inner));
                Assert.True(await SizeAsync(app).ConfigureAwait(true) - waiting == QueuedCount(database), $"{name} waited.");
                Assert.DoesNotContain("committed own " + name, app.EntriesOf(outer));
            }).ConfigureAwait(true);
            await app.DrainAsync().ConfigureAwait(true);

            Assert.Equal(Expected(name, database), Of(app, inner, name));
            Assert.Equal(commits ? Expected("own " + name, database) : ["direct own " + name], Of(app, outer, "own " + name));
        }

        Assert.Empty(app.EntriesOf("logs differ"));
    }, new DeliveryModule());

    [DatabaseTheory, EveryQueue]
    public Task WorkThatReturnsToTheScopeJoinsItsTransactionAgain(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        foreach (var (outer, inner, commits) in Cases)
        {
            var name = $"{outer} {inner} {commits}";
            await RunInTransactionAsync(app, outer, commits, _ => RunInTransactionAsync(app, inner, commits: true, _ =>
                InScopeAsync(app, outer, again => StartAsync(again, name, database)))).ConfigureAwait(true);
            await app.DrainAsync().ConfigureAwait(true);

            Assert.Equal(commits ? Expected(name, database) : ["direct " + name], Of(app, outer, name));
        }
    }, new DeliveryModule());

    [DatabaseTheory, EveryDatabase]
    public Task DataOfAnotherScopeIsNotRolledBack(string database) => TenantQueue.RunAsync(database, "sync", async app =>
    {
        await RunInTransactionAsync(app, "aa", commits: false, async services =>
        {
            await AddItemAsync(services, "lost").ConfigureAwait(true);
            await InScopeAsync(app, "aa", same => AddItemAsync(same, "also lost")).ConfigureAwait(true);
            await InScopeAsync(app, "bb", nested => AddItemAsync(nested, "kept")).ConfigureAwait(true);
        }).ConfigureAwait(true);

        Assert.Empty(await app.ItemsOfAsync("aa").ConfigureAwait(true));
        Assert.Equal(["kept"], await app.ItemsOfAsync("bb").ConfigureAwait(true));
    });

    private static async Task StartAsync(IServiceProvider services, string name, string database)
    {
        var queue = services.GetRequiredService<QueueManager>();
        await queue.DispatchAsync(new TenantJob { Name = name }, Token).ConfigureAwait(true);
        if (database == "pgsql")
            await queue.BatchAsync(new BatchDispatch("batch", [new TenantJob { Name = "batch " + name }]), new DispatchOptions(), Token).ConfigureAwait(true);
        await services.GetRequiredService<IMailManager>().QueueAsync(new Email("user@example.com", name, "Body"), Token).ConfigureAwait(true);
        await services.GetRequiredService<INotifier>().SendAsync(User, new StoredTenantNotice { Content = name }, Token).ConfigureAwait(true);
        var events = services.GetRequiredService<IEventDispatcher>();
        await events.DispatchAsync(new DirectTenantEvent(name), Token).ConfigureAwait(true);
        await events.DispatchAsync(new CommittedBroadcast(name), Token).ConfigureAwait(true);
    }

    /// <summary>The job, the mail, the notification on two channels, and the broadcast. A batch needs PostgreSQL.</summary>
    private static int QueuedCount(string database) => database == "pgsql" ? 6 : 5;

    private static string[] Expected(string name, string database)
    {
        string[] steps = [$"{name}:1", $"committed {name}", $"direct {name}", $"mail {name}", $"mail notice {name}"];
        return [.. (database == "pgsql" ? steps.Append($"batch {name}:1") : steps).Order(StringComparer.Ordinal)];
    }

    private static string[] Of(TenantQueue app, string scope, string name) =>
        [.. app.EntriesOf(scope).Where(entry => entry.EndsWith(" " + name, StringComparison.Ordinal) || entry.EndsWith(name + ":1", StringComparison.Ordinal))
            .Where(entry => name.StartsWith("own", StringComparison.Ordinal) || !entry.Contains("own ", StringComparison.Ordinal))];

    private static async Task<long> SizeAsync(TenantQueue app) =>
        await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(true);

    private static Task InScopeAsync(TenantQueue app, string scope, Func<IServiceProvider, Task> action) =>
        scope == Central
            ? app.Services.GetRequiredService<ITenancy>().RunCentralAsync(action)
            : TenancyWorkspace.InTenantAsync(app.Services, scope, action);

    private static Task RunInTransactionAsync(TenantQueue app, string scope, bool commits, Func<IServiceProvider, Task> work) => InScopeAsync(app, scope, async services =>
    {
        var connection = scope == Central ? services.GetRequiredService<ICentralDatabase>().Connection : services.GetRequiredService<IDatabaseConnection>();
        var transaction = connection.TransactionAsync(async _ =>
        {
            await work(services).ConfigureAwait(true);
            if (!commits)
                throw new TimeoutException();
        }, cancellationToken: Token);
        if (commits)
            await transaction.ConfigureAwait(true);
        else
            await Assert.ThrowsAsync<TimeoutException>(() => transaction).ConfigureAwait(true);
    });

    private static Task<int> AddItemAsync(IServiceProvider services, string name) =>
        services.GetRequiredService<IDatabaseConnection>()
            .ExecuteAsync($"insert into items (id, name) values ({name}, {name})", Token);
}
