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

    private sealed class AlertNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Database];
        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) => new("hello");
    }
}
