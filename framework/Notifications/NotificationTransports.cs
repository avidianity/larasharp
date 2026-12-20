using Larasharp.Framework.Mail.Contracts;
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

    internal static Task SendMailAsync(IMailTransport transport, Delivery delivery, CancellationToken cancellationToken) =>
        transport.SendAsync(new Email(delivery.Route, delivery.Subject, delivery.Body), cancellationToken);
}
