using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Mail;

namespace Larasharp.Framework.Notifications;

/// <summary>Creates a notification transport from its configured driver name.</summary>
public static class NotificationTransports
{
    /// <summary>Creates the driver.</summary>
    /// <param name="driver"><c>log</c> or <c>array</c>.</param>
    /// <param name="logger">The log for the <c>log</c> driver.</param>
    /// <param name="mail">Optional email transport for the mail channel.</param>
    /// <returns>The transport.</returns>
    public static INotificationTransport Create(string driver, ILogger logger, IMailTransport? mail = null) => driver switch
    {
        "log" => new LogTransport(logger, mail),
        "array" => new ArrayTransport(mail),
        _ => throw new ArgumentException($"Unsupported notification driver {driver}.", nameof(driver)),
    };

    internal static async Task<bool> TrySendAsync(INotificationTransport transport, Delivery delivery, CancellationToken cancellationToken)
    {
        if (transport is ArrayTransport arrayTransport)
            return await arrayTransport.TrySendAsync(delivery, cancellationToken).ConfigureAwait(false);
        if (transport is LogTransport logTransport)
            return await logTransport.TrySendAsync(delivery, cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(delivery, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal static async Task<bool> SendMailAsync(IMailTransport transport, Delivery delivery, CancellationToken cancellationToken)
    {
        var email = new Email(delivery.Route, delivery.Subject, delivery.Body);
        if (transport is MailTransport mailTransport)
            return await mailTransport.TrySendAsync(email, cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(email, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
