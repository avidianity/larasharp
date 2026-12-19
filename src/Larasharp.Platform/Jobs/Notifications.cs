using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Larasharp.Platform.Jobs;

/// <summary>Who receives a notification, stored with the queued job.</summary>
/// <param name="Id">A stable recipient ID.</param>
public sealed record Recipient(string Id)
{
    /// <summary>Gets the email address for the <c>mail</c> channel.</summary>
    public string? Email { get; init; }

    /// <summary>Gets the phone number for the <c>text</c> channel.</summary>
    public string? Phone { get; init; }

    /// <summary>Gets the IANA time zone used to render dates and times.</summary>
    public string TimeZone { get; init; } = "UTC";
}

/// <summary>A rendered email.</summary>
/// <param name="Subject">The subject.</param>
/// <param name="Body">The plain text body.</param>
public sealed record MailMessage(string Subject, string Body);

/// <summary>A rendered text message.</summary>
/// <param name="Body">The text.</param>
public sealed record TextMessage(string Body);

/// <summary>Formats values in the recipient's time zone.</summary>
/// <param name="Zone">The time zone.</param>
public sealed record NotificationFormat(TimeZoneInfo Zone)
{
    /// <summary>Formats a time as local date and time.</summary>
    /// <param name="value">The UTC time.</param>
    /// <returns>Text such as <c>2026-12-20 14:30</c>.</returns>
    public string DateTime(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, Zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}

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

/// <summary>A rendered notification on its way to one channel.</summary>
/// <param name="Notification">The notification's registered name.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Recipient">The recipient.</param>
/// <param name="Route">The address on that channel.</param>
/// <param name="Subject">The subject, empty for text messages.</param>
/// <param name="Body">The body.</param>
public sealed record Delivery(string Notification, string Channel, Recipient Recipient, string Route, string Subject, string Body);

/// <summary>Delivers rendered notifications. The driver is picked by configuration.</summary>
public interface INotificationTransport
{
    /// <summary>Delivers one message.</summary>
    /// <param name="delivery">The message.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when delivered.</returns>
    Task SendAsync(Delivery delivery, CancellationToken cancellationToken);
}

/// <summary>The <c>log</c> driver and default: writes each message to the log and sends nothing.</summary>
/// <param name="logger">The log.</param>
public sealed class LogTransport(ILogger logger) : INotificationTransport
{
    /// <inheritdoc />
    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        JobsLog.Notification(logger, delivery.Notification, delivery.Channel, delivery.Route, delivery.Subject, delivery.Body);
        return Task.CompletedTask;
    }
}

/// <summary>The <c>array</c> driver: keeps messages in memory for tests.</summary>
public sealed class ArrayTransport : INotificationTransport
{
    private readonly Lock gate = new();
    private readonly List<Delivery> sent = [];

    /// <summary>Gets the delivered messages in order.</summary>
    public IReadOnlyList<Delivery> Sent
    {
        get
        {
            lock (gate)
                return [.. sent];
        }
    }

    /// <inheritdoc />
    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        lock (gate)
            sent.Add(delivery);
        return Task.CompletedTask;
    }

    /// <summary>Lists messages of one notification type sent to a recipient.</summary>
    /// <typeparam name="T">The notification type.</typeparam>
    /// <param name="recipient">The recipient.</param>
    /// <returns>The matching messages.</returns>
    public IReadOnlyList<Delivery> SentTo<T>(Recipient recipient)
        where T : Notification =>
        [.. Sent.Where(delivery => delivery.Recipient == recipient && delivery.Notification == JobRegistry.NameOf(typeof(T)))];
}

/// <summary>Creates a notification transport from its configured driver name.</summary>
public static class NotificationTransports
{
    /// <summary>Creates the driver.</summary>
    /// <param name="driver"><c>log</c> or <c>array</c>.</param>
    /// <param name="logger">The log for the <c>log</c> driver.</param>
    /// <returns>The transport.</returns>
    public static INotificationTransport Create(string driver, ILogger logger) => driver switch
    {
        "log" => new LogTransport(logger),
        "array" => new ArrayTransport(),
        _ => throw new ArgumentException($"Unsupported notification driver {driver}; real delivery is not available yet.", nameof(driver)),
    };
}

/// <summary>The <c>Notify</c> service: queues one job per channel.</summary>
/// <param name="queue">The queue.</param>
/// <param name="options">Where to queue notification jobs.</param>
public sealed class Notifier(QueueManager queue, Dispatch options)
{
    /// <summary>Queues a notification for each channel the notification picks.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="notification">The notification.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when every channel is queued.</returns>
    public async Task SendAsync(Recipient recipient, Notification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(notification);
        var registry = queue.Runtime.Registry;
        foreach (var channel in notification.Via(recipient))
        {
            var job = new SendNotificationJob
            {
                Channel = channel,
                Recipient = recipient,
                Notification = JobRegistry.NameOf(notification.GetType()),
                Data = JobRegistry.Serialize(notification),
            };
            await queue.DispatchAsync(job, options, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Renders a notification for one channel and hands it to the configured transport.</summary>
public sealed class SendNotificationJob : Job
{
    /// <summary>Gets the channel.</summary>
    public required string Channel { get; init; }

    /// <summary>Gets the recipient.</summary>
    public required Recipient Recipient { get; init; }

    /// <summary>Gets the notification's registered name.</summary>
    public required string Notification { get; init; }

    /// <summary>Gets the notification as JSON.</summary>
    public required string Data { get; init; }

    /// <inheritdoc />
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var notification = (Notification)context.Runtime.Registry.Deserialize(Notification, Data);
        var format = new NotificationFormat(TimeZoneInfo.FindSystemTimeZoneById(Recipient.TimeZone));
        var transport = (INotificationTransport)context.Runtime.Create(typeof(INotificationTransport));
        return transport.SendAsync(Render(notification, format), cancellationToken);
    }

    private Delivery Render(Notification notification, NotificationFormat format) => Channel switch
    {
        Jobs.Notification.Mail => Mail(notification.ToMail(Recipient, format)),
        Jobs.Notification.Text => new Delivery(Notification, Channel, Recipient, Route(Recipient.Phone), "",
            notification.ToText(Recipient, format).Body),
        _ => throw new NotSupportedException($"Unknown notification channel {Channel}."),
    };

    private Delivery Mail(MailMessage message) =>
        new(Notification, Channel, Recipient, Route(Recipient.Email), message.Subject, message.Body);

    private string Route(string? address) =>
        address ?? throw new InvalidOperationException($"Recipient {Recipient.Id} has no {Channel} address.");
}
