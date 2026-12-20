using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications;

/// <summary>One message class per notification, like Laravel's notifications. Every notification is queued.</summary>
public abstract class Notification
{
    /// <summary>The email channel name.</summary>
    public const string Mail = "mail";

    /// <summary>The text message channel name.</summary>
    public const string Text = "text";

    /// <summary>Picks the channels for a recipient.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <returns>Channel names from <see cref="Mail"/> and <see cref="Text"/>.</returns>
    public abstract IReadOnlyList<string> Via(Recipient recipient);

    /// <summary>Customizes queue dispatch options for one channel.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="channel">The channel name.</param>
    /// <param name="defaults">The notifier's default dispatch options.</param>
    /// <returns>The dispatch options for that channel.</returns>
    public virtual DispatchOptions DispatchFor(Recipient recipient, string channel, DispatchOptions defaults) => defaults;

    /// <summary>Renders the email.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="format">Formats values in the recipient's time zone.</param>
    /// <returns>The email.</returns>
    public virtual MailMessage ToMail(Recipient recipient, NotificationFormat format) =>
        throw new NotSupportedException($"{GetType().Name} has no mail form.");

    /// <summary>Renders the text message.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="format">Formats values in the recipient's time zone.</param>
    /// <returns>The text message.</returns>
    public virtual TextMessage ToText(Recipient recipient, NotificationFormat format) =>
        throw new NotSupportedException($"{GetType().Name} has no text form.");
}
