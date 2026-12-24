using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Messages;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

internal sealed class TenantNotice : Notification
{
    public override IReadOnlyList<string> Via(Recipient recipient) => [Mail];

    public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Notice", "Body");
}
