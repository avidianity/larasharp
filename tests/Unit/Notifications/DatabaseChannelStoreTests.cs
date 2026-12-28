using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Messages;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class DatabaseChannelStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("log")]
    [InlineData("array")]
    public async Task SendingToDatabaseChannelWithoutStoreFailsWithPackageHint(string driver)
    {
        var transport = NotificationTransports.Create(driver, NullLogger.Instance);
        var delivery = NotificationChannel.Database.Render(new AlertNotice(), new Recipient("user-1"), new NotificationFormat(TimeZoneInfo.Utc));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(delivery, Token));
        Assert.Contains("INotificationStore", error.Message, StringComparison.Ordinal);
        Assert.Contains("Larasharp.Notifications.Database", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MemoryStoreDeduplicatesRepeatedSaveWithoutResettingReadStateOrTouchingOtherRecipient()
    {
        var store = new MemoryNotificationStore();
        var id = Guid.Parse("0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10");
        await store.SaveAsync(new StoredNotification(id, "user-1", "alert", "first", Now), Token);
        Assert.True(await store.MarkAsReadAsync(id, "user-1", Now.AddMinutes(1), Token));

        // Repeated delivery for the same recipient keeps one row and preserves read_at.
        await store.SaveAsync(new StoredNotification(id, "user-1", "alert", "retry", Now.AddMinutes(2)), Token);
        // Attempt with another recipient must never touch the existing row.
        await store.SaveAsync(new StoredNotification(id, "user-2", "alert", "other", Now.AddMinutes(3)), Token);

        var list = await store.ListAsync("user-1", unreadOnly: false, Token);
        var item = Assert.Single(list);
        Assert.Equal("first", item.Data);
        Assert.Equal(Now.AddMinutes(1), item.ReadAt);
        Assert.Empty(await store.ListAsync("user-2", unreadOnly: false, Token));
    }

    [Fact]
    public void MemoryStoreSingleServerFixNamesDatabasePackage()
    {
        var store = new MemoryNotificationStore();
        Assert.Contains("Larasharp.Notifications.Database", store.SingleServerFix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LegacyQueuedPayloadWithoutNotificationIdDerivesStableDistinctIdsAcrossRetries()
    {
        var store = new MemoryNotificationStore();
        var transport = new Larasharp.Framework.Notifications.Transports.ArrayTransport(store: store);
        var registry = new Larasharp.Framework.Queue.JobRegistry().Add(typeof(AlertNotice), typeof(SendNotificationJob));
        await using var services = new ServiceCollection()
            .AddSingleton<Larasharp.Framework.Notifications.Contracts.INotificationTransport>(transport)
            .BuildServiceProvider();
        var setup = new Larasharp.Framework.Queue.QueueSetup
        {
            Connections = [new Larasharp.Framework.Queue.QueueConnection("sync", new Larasharp.Framework.Queue.Drivers.NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new Larasharp.Framework.Foundation.MemoryAtomicStore(new Larasharp.Framework.Support.Clock()),
            Services = services,
        };
        var runtime = new Larasharp.Framework.Queue.Workers.JobRuntime(setup);
        var noticeJson = Larasharp.Framework.Queue.JobRegistry.Serialize(new AlertNotice());
        var legacyJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            Channel = Notification.Database,
            Recipient = new Recipient("user-1"),
            Notification = Larasharp.Framework.Queue.JobRegistry.NameOf(typeof(AlertNotice)),
            Data = noticeJson,
        });
        var payload = new Larasharp.Framework.Queue.JobPayload
        {
            Id = Guid.Parse("0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b99"),
            Job = Larasharp.Framework.Queue.JobRegistry.NameOf(typeof(SendNotificationJob)),
            Data = legacyJson,
        };

        // Two attempts of the same legacy payload must keep one row and preserve read_at.
        var attempt1 = (SendNotificationJob)registry.Deserialize(payload.Job, payload.Data);
        await attempt1.HandleAsync(new Larasharp.Framework.Queue.JobContext(payload, "sync", runtime, Token), Token);
        var first = Assert.Single(await store.ListAsync("user-1", unreadOnly: true, Token));
        Assert.True(await store.MarkAsReadAsync(first.Id, "user-1", Now, Token));

        var attempt2 = (SendNotificationJob)registry.Deserialize(payload.Job, payload.Data);
        await attempt2.HandleAsync(new Larasharp.Framework.Queue.JobContext(payload, "sync", runtime, Token), Token);
        var afterRetry = Assert.Single(await store.ListAsync("user-1", unreadOnly: false, Token));
        Assert.Equal(first.Id, afterRetry.Id);
        Assert.Equal(Now, afterRetry.ReadAt);

        // A different recipient with the same payload ID must get a distinct derived ID.
        var otherLegacyJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            Channel = Notification.Database,
            Recipient = new Recipient("user-2"),
            Notification = Larasharp.Framework.Queue.JobRegistry.NameOf(typeof(AlertNotice)),
            Data = noticeJson,
        });
        var otherPayload = payload with { Data = otherLegacyJson };
        var otherAttempt = (SendNotificationJob)registry.Deserialize(otherPayload.Job, otherPayload.Data);
        await otherAttempt.HandleAsync(new Larasharp.Framework.Queue.JobContext(otherPayload, "sync", runtime, Token), Token);
        var other = Assert.Single(await store.ListAsync("user-2", unreadOnly: true, Token));
        Assert.NotEqual(first.Id, other.Id);
    }

    private sealed class AlertNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Database];
        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) => new("hello");
    }
}
