using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Logging.Abstractions;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class DatabaseChannelStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendingToDatabaseChannelWithoutStoreFailsWithPackageHint(bool useLog)
    {
        INotificationTransport transport = useLog ? new LogTransport(NullLogger.Instance) : new ArrayTransport();
        var delivery = NotificationChannel.Database.Render(new AlertNotice(), new Recipient("user-1"), new NotificationFormat(TimeZoneInfo.Utc));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(delivery, Token));
        Assert.Contains("INotificationStore", error.Message, StringComparison.Ordinal);
        Assert.Contains("Larasharp.Notifications.Database", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MemoryStoreDeduplicatesRepeatedSaveWithoutResettingReadStateOrTouchingOtherRecipient()
    {
        var store = new MemoryNotificationStore();
        var id = Ulid.Parse("01jfb000000000000000000010", CultureInfo.InvariantCulture);
        await store.SaveAsync(new StoredNotification(id, "user", "user-1", "alert", """{"step":"first"}""", Now), Token);
        Assert.True(await store.MarkAsReadAsync(id, "user", "user-1", Now.AddMinutes(1), Token));

        // Repeated delivery for the same recipient keeps one row and preserves read_at.
        await store.SaveAsync(new StoredNotification(id, "user", "user-1", "alert", """{"step":"retry"}""", Now.AddMinutes(2)), Token);
        // Attempt with another recipient or another recipient type must never touch the existing row.
        await store.SaveAsync(new StoredNotification(id, "user", "user-2", "alert", """{"step":"other"}""", Now.AddMinutes(3)), Token);
        await store.SaveAsync(new StoredNotification(id, "admin", "user-1", "alert", """{"step":"admin"}""", Now.AddMinutes(3)), Token);

        var list = await store.ListAsync("user", "user-1", unreadOnly: false, Token);
        var item = Assert.Single(list);
        Assert.Equal("""{"step":"first"}""", item.Data);
        Assert.Equal(Now.AddMinutes(1), item.ReadAt);
        Assert.Empty(await store.ListAsync("user", "user-2", unreadOnly: false, Token));
        Assert.Empty(await store.ListAsync("admin", "user-1", unreadOnly: false, Token));
    }

    [Fact]
    public async Task MemoryStoreRejectsNonJsonAndSeparatesRecipientsSharingAnIdAcrossTypes()
    {
        var store = new MemoryNotificationStore();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.SaveAsync(new StoredNotification(Ulid.New(), "user", "1", "alert", "not json", Now), Token));

        var userId = Ulid.New();
        var orgId = Ulid.New();
        await store.SaveAsync(new StoredNotification(userId, "user", "42", "alert", """{"who":"user"}""", Now), Token);
        await store.SaveAsync(new StoredNotification(orgId, "org", "42", "alert", """{"who":"org"}""", Now), Token);

        Assert.Equal([userId], (await store.ListAsync("user", "42", unreadOnly: false, Token)).Select(static n => n.Id));
        Assert.Equal([orgId], (await store.ListAsync("org", "42", unreadOnly: false, Token)).Select(static n => n.Id));
        Assert.False(await store.MarkAsReadAsync(userId, "org", "42", Now.AddMinutes(1), Token));
        Assert.False(await store.DeleteAsync(userId, "org", "42", Token));
    }

    [Fact]
    public async Task MemoryStoreTruncatesTimestampsToMicrosecondsLikeDatabaseStores()
    {
        var store = new MemoryNotificationStore();
        var lowerId = Ulid.Parse("01jfb000000000000000000010", CultureInfo.InvariantCulture);
        var higherId = Ulid.Parse("01jfb000000000000000000020", CultureInfo.InvariantCulture);
        await store.SaveAsync(new StoredNotification(higherId, "user", "42", "alert", """{"n":1}""", Now), Token);
        await store.SaveAsync(new StoredNotification(lowerId, "user", "42", "alert", """{"n":2}""", Now.AddTicks(1)), Token);

        var list = await store.ListAsync("user", "42", unreadOnly: false, Token);
        Assert.Equal([higherId, lowerId], list.Select(static n => n.Id));
        Assert.Equal(Now, list[1].CreatedAt);
    }

    [Fact]
    public void RecipientTypeUsesAttributeOrRegisteredTypeNameWithStableDefault()
    {
        Assert.Equal(Recipient.DefaultType, new Recipient("1").Type);
        Assert.Equal("customer", Recipient.TypeOf<NamedRecipient>());
        Assert.Equal(typeof(DefaultNamedRecipient).FullName, Recipient.TypeOf<DefaultNamedRecipient>());
        _ = (new NamedRecipient(), new DefaultNamedRecipient());
        var recipient = Recipient.For<NamedRecipient>("42");
        Assert.Equal("customer", recipient.Type);
        Assert.Equal("42", recipient.Id);
        Assert.NotEqual(new Recipient("42") { Type = "customer" }, new Recipient("42") { Type = "admin" });
        Assert.Throws<ArgumentException>(() => new RecipientTypeAttribute(" "));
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
        var transport = new ArrayTransport(store: store);
        var registry = new Larasharp.Framework.Queue.JobRegistry().Add(typeof(AlertNotice), typeof(SendNotificationJob));
        await using var services = new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .BuildServiceProvider();
        var setup = new Larasharp.Framework.Queue.QueueSetup
        {
            Connections = [new Larasharp.Framework.Queue.QueueConnection("sync", new Larasharp.Framework.Queue.Drivers.NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new Larasharp.Framework.Foundation.MemoryAtomicStore(new Clock()),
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
        var first = Assert.Single(await store.ListAsync(Recipient.DefaultType, "user-1", unreadOnly: true, Token));
        Assert.True(await store.MarkAsReadAsync(first.Id, Recipient.DefaultType, "user-1", Now, Token));

        var attempt2 = (SendNotificationJob)registry.Deserialize(payload.Job, payload.Data);
        await attempt2.HandleAsync(new Larasharp.Framework.Queue.JobContext(payload, "sync", runtime, Token), Token);
        var afterRetry = Assert.Single(await store.ListAsync(Recipient.DefaultType, "user-1", unreadOnly: false, Token));
        Assert.Equal(first.Id, afterRetry.Id);
        Assert.Equal(Now, afterRetry.ReadAt);

        // A different recipient type with the same ID and payload ID must get a distinct derived ID.
        var otherLegacyJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            Channel = Notification.Database,
            Recipient = new Recipient("user-1") { Type = "admin" },
            Notification = Larasharp.Framework.Queue.JobRegistry.NameOf(typeof(AlertNotice)),
            Data = noticeJson,
        });
        var otherPayload = payload with { Data = otherLegacyJson };
        var otherAttempt = (SendNotificationJob)registry.Deserialize(otherPayload.Job, otherPayload.Data);
        await otherAttempt.HandleAsync(new Larasharp.Framework.Queue.JobContext(otherPayload, "sync", runtime, Token), Token);
        var other = Assert.Single(await store.ListAsync("admin", "user-1", unreadOnly: true, Token));
        Assert.NotEqual(first.Id, other.Id);
    }

    [RecipientType("customer")]
    private sealed record NamedRecipient;

    private sealed record DefaultNamedRecipient;

    private sealed class AlertNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Database];
        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) => new("""{"message":"hello"}""");
    }
}
