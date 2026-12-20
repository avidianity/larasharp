using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications;

namespace Larasharp.Tests.Support.Notifications;

internal sealed class InvoiceReady : Notification
{
    public required DateTimeOffset DueAt { get; init; }

    public override IReadOnlyList<string> Via(Recipient recipient)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        return [.. new[] { recipient.Email is null ? null : Mail, recipient.Phone is null ? null : Text }.OfType<string>()];
    }

    public override MailMessage ToMail(Recipient recipient, NotificationFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return new MailMessage("Invoice ready", $"Due {format.DateTime(DueAt)}");
    }

    public override TextMessage ToText(Recipient recipient, NotificationFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return new TextMessage($"Invoice due {format.DateTime(DueAt)}");
    }
}
