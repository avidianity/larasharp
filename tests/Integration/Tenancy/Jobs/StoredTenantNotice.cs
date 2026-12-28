using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Messages;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

internal sealed class StoredTenantNotice : Notification
{
    public required string Content { get; init; }

    public override IReadOnlyList<string> Via(Recipient recipient) => [Database, Mail];

    public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) =>
        new(System.Text.Json.JsonSerializer.Serialize(new { content = Content }));

    public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("notice " + Content, "Body");
}
