using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Sends mail, notifications, and events of two tenants, at once and through a queue.</summary>
[Trait("Category", "Integration")]
public sealed class TenantDeliveryTests
{
    private static readonly string[] Codes = ["aa", "bb"];
    private static readonly Recipient User = new("1") { Email = "user@example.com" };

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    public Task DirectAndQueuedDeliveriesStayInTheirTenant(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        foreach (var code in Codes)
        {
            await TenancyWorkspace.InTenantAsync(app.Services, code, async services =>
            {
                await services.GetRequiredService<IMailManager>().SendAsync(new Email("user@example.com", "direct " + code, "Body"), Token).ConfigureAwait(true);
                await services.GetRequiredService<IMailManager>().QueueAsync(new Email("user@example.com", "queued " + code, "Body"), Token).ConfigureAwait(true);
                await services.GetRequiredService<INotifier>().SendNowAsync([User], new StoredTenantNotice { Content = "direct " + code }, Token).ConfigureAwait(true);
                await services.GetRequiredService<INotifier>().SendAsync(User, new StoredTenantNotice { Content = "queued " + code }, Token).ConfigureAwait(true);
                await services.GetRequiredService<IEventDispatcher>().DispatchAsync(new DirectTenantEvent(code), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }

        await app.DrainAsync().ConfigureAwait(true);

        foreach (var code in Codes)
        {
            Assert.Equal(
                [$"committed {code}", $"direct {code}", $"mail direct {code}", $"mail notice direct {code}", $"mail notice queued {code}", $"mail queued {code}"],
                app.EntriesOf(code).Where(static entry => !entry.StartsWith("processed", StringComparison.Ordinal)));
            Assert.Equal([$"committed {code}", $"direct {code}"], await app.ItemsOfAsync(code).ConfigureAwait(true));
            await TenancyWorkspace.InTenantAsync(app.Services, code, async services =>
            {
                var store = services.GetRequiredService<INotificationStore>();
                var stored = await store.ListAsync("1", unreadOnly: true, Token).ConfigureAwait(true);
                Assert.Equal(["direct " + code, "queued " + code], stored.Select(static item => item.Data).Order(StringComparer.Ordinal));
                await store.MarkAllAsReadAsync("1", app.Clock.GetUtcNow(), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }

        Assert.Empty(app.EntriesOf("central"));
        Assert.Empty(app.EntriesOf("logs differ"));
    }, new DeliveryModule());

    [DatabaseTheory, EveryQueue]
    public Task ListenerWaitsForACentralTransactionAndThenRunsInItsTenant(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        var tenancy = app.Services.GetRequiredService<ITenancy>();
        await tenancy.RunCentralAsync(central => central.GetRequiredService<ICentralDatabase>().Connection.TransactionAsync(async _ =>
        {
            foreach (var code in Codes)
            {
                await TenancyWorkspace.InTenantAsync(app.Services, code, services =>
                    services.GetRequiredService<IEventDispatcher>().DispatchAsync(new DirectTenantEvent(code), Token)).ConfigureAwait(true);
                Assert.Equal(["direct " + code], app.EntriesOf(code));
            }
        }, cancellationToken: Token)).ConfigureAwait(true);

        foreach (var code in Codes)
        {
            Assert.Equal([$"committed {code}", $"direct {code}"], app.EntriesOf(code));
            Assert.Equal([$"committed {code}", $"direct {code}"], await app.ItemsOfAsync(code).ConfigureAwait(true));
        }
    }, new DeliveryModule());

    [DatabaseTheory, EveryQueue]
    public Task ListenerOfARolledBackTransactionNeverRuns(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        await Assert.ThrowsAsync<TimeoutException>(() => app.Services.GetRequiredService<ITenancy>().RunCentralAsync(central =>
            central.GetRequiredService<ICentralDatabase>().Connection.TransactionAsync(async _ =>
            {
                await TenancyWorkspace.InTenantAsync(app.Services, "aa", services =>
                    services.GetRequiredService<IEventDispatcher>().DispatchAsync(new DirectTenantEvent("aa"), Token)).ConfigureAwait(true);
                throw new TimeoutException();
            }, cancellationToken: Token))).ConfigureAwait(true);

        Assert.Equal(["direct aa"], app.EntriesOf("aa"));
        Assert.Equal(["direct aa"], await app.ItemsOfAsync("aa").ConfigureAwait(true));
    }, new DeliveryModule());
}
