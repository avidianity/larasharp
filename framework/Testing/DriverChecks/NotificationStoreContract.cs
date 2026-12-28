using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Testing.DriverChecks;

internal static class NotificationStoreContract
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    public static async Task VerifyAsync(Func<INotificationStore> createStore, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createStore);
        var store = createStore() ?? throw new InvalidOperationException("Notification store factory returned null.");
        var r1 = "recipient-" + Guid.NewGuid().ToString("N");
        var r2 = "recipient-" + Guid.NewGuid().ToString("N");

        var ids = Enumerable.Range(0, 5).Select(_ => Ulid.New()).Order().ToArray();
        // Give the oldest notification the highest ID so ordering only by ID desc fails.
        var tieLow = new StoredNotification(ids[0], "user", r1, "alert", """{"n":1}""", BaseTime.AddMinutes(1).AddTicks(1));
        var other = new StoredNotification(ids[1], "user", r2, "alert", """{"who":"other"}""", BaseTime.AddMinutes(2));
        var tieHigh = new StoredNotification(ids[2], "user", r1, "alert", """{"n":2}""", BaseTime.AddMinutes(1));
        var sameIdOtherType = new StoredNotification(ids[3], "admin", r1, "alert", """{"who":"admin"}""", BaseTime.AddMinutes(2));
        var oldest = new StoredNotification(ids[4], "user", r1, "alert", """{"text":"first"}""", BaseTime);

        try
        {
            _ = await ContractAssert.ThrowsAsync<ArgumentException>(
                () => store.SaveAsync(new StoredNotification(Ulid.New(), "user", r1, "alert", "not json", BaseTime), cancellationToken),
                "notifications.data.json").ConfigureAwait(false);

            await store.SaveAsync(tieLow, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(oldest, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(tieHigh, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(other, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(sameIdOtherType, cancellationToken).ConfigureAwait(false);

            var all = await store.ListAsync("user", r1, unreadOnly: false, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(
                all.Select(static item => item.Id).SequenceEqual([tieHigh.Id, tieLow.Id, oldest.Id]),
                "notifications.list.order", "ListAsync must order by created_at desc (microsecond precision), id desc.");
            AssertStoredNotificationEqual(tieHigh, all[0], "notifications.list.fields", "notifications.data.roundtrip");
            AssertStoredNotificationEqual(tieLow, all[1], "notifications.list.fields", "notifications.data.roundtrip");
            AssertStoredNotificationEqual(oldest, all[2], "notifications.list.fields", "notifications.data.roundtrip");
            var adminList = await store.ListAsync("admin", r1, unreadOnly: false, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(
                adminList.Select(static item => item.Id).SequenceEqual([sameIdOtherType.Id]),
                "notifications.recipient_type.isolation", "Recipients sharing an ID with different types must stay isolated.");
            AssertStoredNotificationEqual(sameIdOtherType, adminList[0], "notifications.list.fields", "notifications.data.roundtrip");

            ContractAssert.That(!await store.MarkAsReadAsync(other.Id, "user", r1, BaseTime.AddMinutes(5), cancellationToken).ConfigureAwait(false),
                "notifications.isolation.mark_read", "MarkAsReadAsync must ignore another recipient's ID.");
            ContractAssert.That(!await store.MarkAsReadAsync(sameIdOtherType.Id, "user", r1, BaseTime.AddMinutes(5), cancellationToken).ConfigureAwait(false),
                "notifications.isolation.mark_read", "MarkAsReadAsync must ignore another recipient type.");
            ContractAssert.That(!await store.DeleteAsync(other.Id, "user", r1, cancellationToken).ConfigureAwait(false),
                "notifications.isolation.delete", "DeleteAsync must ignore another recipient.");
            ContractAssert.That(!await store.DeleteAsync(sameIdOtherType.Id, "user", r1, cancellationToken).ConfigureAwait(false),
                "notifications.isolation.delete", "DeleteAsync must ignore another recipient type.");

            var readAt = BaseTime.AddMinutes(5);
            ContractAssert.That(await store.MarkAsReadAsync(tieHigh.Id, "user", r1, readAt, cancellationToken).ConfigureAwait(false),
                "notifications.mark_read", "MarkAsReadAsync must return true when marking an unread notification.");
            ContractAssert.That(!await store.MarkAsReadAsync(tieHigh.Id, "user", r1, readAt.AddMinutes(1), cancellationToken).ConfigureAwait(false),
                "notifications.mark_read.idempotent", "MarkAsReadAsync must return false when already read.");

            // Test MarkAsUnreadAsync isolation against a record that is actually read.
            ContractAssert.That(!await store.MarkAsUnreadAsync(tieHigh.Id, "user", r2, cancellationToken).ConfigureAwait(false),
                "notifications.isolation.mark_unread", "MarkAsUnreadAsync must ignore another recipient's ID.");
            ContractAssert.That(!await store.MarkAsUnreadAsync(tieHigh.Id, "admin", r1, cancellationToken).ConfigureAwait(false),
                "notifications.isolation.mark_unread", "MarkAsUnreadAsync must ignore another recipient type.");

            var unread = await store.ListAsync("user", r1, unreadOnly: true, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(
                unread.Select(static item => item.Id).SequenceEqual([tieLow.Id, oldest.Id]),
                "notifications.list.unread", "ListAsync(unreadOnly: true) must exclude read notifications.");

            await store.SaveAsync(tieHigh with { Data = """{"n":99}""", ReadAt = null }, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(tieHigh with { RecipientId = r2, Data = """{"n":98}""", ReadAt = null }, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(tieHigh with { RecipientType = "admin", Data = """{"n":97}""", ReadAt = null }, cancellationToken).ConfigureAwait(false);
            var afterRepeat = await store.ListAsync("user", r1, unreadOnly: false, cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(3, afterRepeat.Count, "notifications.save.idempotent");
            ContractAssert.JsonEqual("""{"n":2}""", afterRepeat[0].Data, "notifications.save.idempotent");
            ContractAssert.Equal(readAt, afterRepeat[0].ReadAt, "notifications.save.idempotent");
            ContractAssert.Equal(1, (await store.ListAsync("user", r2, unreadOnly: false, cancellationToken).ConfigureAwait(false)).Count, "notifications.save.idempotent");
            ContractAssert.Equal(1, (await store.ListAsync("admin", r1, unreadOnly: false, cancellationToken).ConfigureAwait(false)).Count, "notifications.save.idempotent");

            ContractAssert.That(await store.MarkAsUnreadAsync(tieHigh.Id, "user", r1, cancellationToken).ConfigureAwait(false),
                "notifications.mark_unread", "MarkAsUnreadAsync must return true for a read notification.");
            ContractAssert.That(!await store.MarkAsUnreadAsync(tieHigh.Id, "user", r1, cancellationToken).ConfigureAwait(false),
                "notifications.mark_unread.idempotent", "MarkAsUnreadAsync must return false for an unread notification.");
            ContractAssert.Equal(3, await store.MarkAllAsReadAsync("user", r1, readAt.AddMinutes(2), cancellationToken).ConfigureAwait(false), "notifications.mark_all_read");
            ContractAssert.Equal(0, await store.MarkAllAsReadAsync("user", r1, readAt.AddMinutes(3), cancellationToken).ConfigureAwait(false), "notifications.mark_all_read.idempotent");
            ContractAssert.Equal(0, (await store.ListAsync("user", r1, unreadOnly: true, cancellationToken).ConfigureAwait(false)).Count, "notifications.mark_all_read");
            ContractAssert.Equal(1, (await store.ListAsync("admin", r1, unreadOnly: true, cancellationToken).ConfigureAwait(false)).Count, "notifications.mark_all_read.isolation");

            ContractAssert.That(await store.DeleteAsync(oldest.Id, "user", r1, cancellationToken).ConfigureAwait(false),
                "notifications.delete", "DeleteAsync must return true when removing an existing notification.");
            ContractAssert.That(!await store.DeleteAsync(oldest.Id, "user", r1, cancellationToken).ConfigureAwait(false),
                "notifications.delete.idempotent", "DeleteAsync must return false when already deleted.");
            ContractAssert.That(
                (await store.ListAsync("user", r1, unreadOnly: false, cancellationToken).ConfigureAwait(false))
                    .Select(static item => item.Id).SequenceEqual([tieHigh.Id, tieLow.Id]),
                "notifications.delete", "Deleted notification must not appear in ListAsync.");
        }
        finally
        {
            using var cleanup = ContractAssert.CleanupTokenSource();
            var ct = cleanup.Token;
            await store.DeleteAsync(tieLow.Id, "user", r1, ct).ConfigureAwait(false);
            await store.DeleteAsync(tieHigh.Id, "user", r1, ct).ConfigureAwait(false);
            await store.DeleteAsync(oldest.Id, "user", r1, ct).ConfigureAwait(false);
            await store.DeleteAsync(other.Id, "user", r2, ct).ConfigureAwait(false);
            await store.DeleteAsync(sameIdOtherType.Id, "admin", r1, ct).ConfigureAwait(false);
        }
    }

    private static void AssertStoredNotificationEqual(
        StoredNotification expected,
        StoredNotification actual,
        string fieldsRule,
        string dataRule)
    {
        var normalized = expected.NormalizeTimestamps();
        ContractAssert.Equal(normalized.Id, actual.Id, fieldsRule);
        ContractAssert.Equal(normalized.RecipientType, actual.RecipientType, fieldsRule);
        ContractAssert.Equal(normalized.RecipientId, actual.RecipientId, fieldsRule);
        ContractAssert.Equal(normalized.Type, actual.Type, fieldsRule);
        ContractAssert.Equal(normalized.CreatedAt, actual.CreatedAt, fieldsRule);
        ContractAssert.Equal(normalized.ReadAt, actual.ReadAt, fieldsRule);
        ContractAssert.JsonEqual(normalized.Data, actual.Data, dataRule);
    }
}
