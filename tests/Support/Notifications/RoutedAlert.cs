using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Notifications;

internal sealed class RoutedAlert : Notification
{
    public string? MailConnection { get; init; }
    public string? MailQueue { get; init; }
    public TimeSpan MailDelay { get; init; }
    public bool? MailAfterCommit { get; init; }
    public string? TextConnection { get; init; }
    public string? TextQueue { get; init; }
    public TimeSpan TextDelay { get; init; }
    public bool? TextAfterCommit { get; init; }
    public bool ReturnNullForText { get; init; }

    public override IReadOnlyList<string> Via(Recipient recipient) =>
        recipient.Phone is null ? [Mail] : [Mail, Text];

    public override DispatchOptions DispatchFor(Recipient recipient, string channel, DispatchOptions defaults)
    {
        if (channel == Mail)
        {
            return defaults with
            {
                Connection = MailConnection ?? defaults.Connection,
                Queue = MailQueue ?? defaults.Queue,
                Delay = MailDelay,
                AfterCommit = MailAfterCommit ?? defaults.AfterCommit,
            };
        }
        if (ReturnNullForText)
            return null!;
        return defaults with
        {
            Connection = TextConnection ?? defaults.Connection,
            Queue = TextQueue ?? defaults.Queue,
            Delay = TextDelay,
            AfterCommit = TextAfterCommit ?? defaults.AfterCommit,
        };
    }

    public override MailMessage ToMail(Recipient recipient, NotificationFormat format) =>
        new("Alert", "Mail body");

    public override TextMessage ToText(Recipient recipient, NotificationFormat format) =>
        new("Text body");
}
