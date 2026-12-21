using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Notifications;

/// <summary>One message class per notification, like Laravel's notifications. Every notification is queued.</summary>
public abstract class Notification
{
    /// <summary>The email channel name.</summary>
    public const string Mail = "mail";

    /// <summary>The text message channel name.</summary>
    public const string Text = "text";

    /// <summary>The database persistence channel name.</summary>
    public const string Database = "database";

    /// <summary>Gets the maximum attempts, or null to use the worker default. Zero means unlimited.</summary>
    protected internal virtual int? Tries => null;

    /// <summary>Gets the maximum unhandled exceptions before failing, or null for no separate limit.</summary>
    protected internal virtual int? MaxExceptions => null;

    /// <summary>Gets the delays between attempts; the last delay repeats. Null uses the worker default.</summary>
    protected internal virtual IReadOnlyList<TimeSpan>? Backoff => null;

    /// <summary>Gets the time limit for one attempt, or null to use the worker default.</summary>
    protected internal virtual TimeSpan? Timeout => null;

    /// <summary>Gets a value indicating whether a timeout fails the notification job immediately.</summary>
    protected internal virtual bool FailOnTimeout => false;

    /// <summary>Gets whether dispatch waits for an ambient transaction commit, or null to inherit the connection default.</summary>
    protected internal virtual bool? AfterCommit => null;

    /// <summary>Gets optional per-channel queue names (e.g. <c>mail -&gt; emails</c>).</summary>
    protected internal virtual IReadOnlyDictionary<string, string>? ViaQueues => null;

    /// <summary>Gets optional per-channel queue connection names.</summary>
    protected internal virtual IReadOnlyDictionary<string, string>? ViaConnections => null;

    /// <summary>Gets optional per-channel delivery delays.</summary>
    protected internal virtual IReadOnlyDictionary<string, TimeSpan>? ViaDelays => null;

    /// <summary>Returns the time after which no further attempt starts, evaluated at dispatch.</summary>
    /// <param name="now">The dispatch time.</param>
    /// <returns>The deadline, or null for none.</returns>
    protected internal virtual DateTimeOffset? RetryUntil(DateTimeOffset now) => null;

    /// <summary>Returns job middleware executed around queued delivery for one channel.</summary>
    public virtual IReadOnlyList<IJobMiddleware> Middleware(Recipient recipient, string channel) => [];

    /// <summary>Returns false to skip delivery on <paramref name="channel"/> right before rendering.</summary>
    public virtual Task<bool> ShouldSendAsync(Recipient recipient, string channel, CancellationToken cancellationToken) =>
        Task.FromResult(true);

    /// <summary>Runs once after the notification job has failed for good.</summary>
    /// <param name="context">The last attempt's context.</param>
    /// <param name="exception">The last exception.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the hook is done.</returns>
    public virtual Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Picks the channels for a recipient.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <returns>Channel names from <see cref="Mail"/> and <see cref="Text"/>.</returns>
    public abstract IReadOnlyList<string> Via(Recipient recipient);

    /// <summary>Customizes queue dispatch options for one channel.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="channel">The channel name.</param>
    /// <param name="defaults">The notifier's default dispatch options.</param>
    /// <returns>The dispatch options for that channel.</returns>
    public virtual DispatchOptions DispatchFor(Recipient recipient, string channel, DispatchOptions defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var queue = Lookup(ViaQueues, channel);
        var connection = Lookup(ViaConnections, channel);
        var delay = LookupDelay(channel);
        if (queue is null && connection is null && delay is null && AfterCommit is null)
            return defaults;
        return new DispatchOptions
        {
            Connection = connection ?? defaults.Connection,
            Queue = queue ?? defaults.Queue,
            Delay = delay ?? defaults.Delay,
            AfterCommit = AfterCommit ?? defaults.AfterCommit,
        };
    }

    private static string? Lookup(IReadOnlyDictionary<string, string>? map, string channel) =>
        map is not null && map.TryGetValue(channel, out var value) ? value : null;

    private TimeSpan? LookupDelay(string channel)
    {
        if (ViaDelays is null || !ViaDelays.TryGetValue(channel, out var delay))
            return null;
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero, nameof(ViaDelays));
        return delay;
    }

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

    /// <summary>Renders the database notification payload.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="format">Formats values in the recipient's time zone.</param>
    /// <returns>The database payload.</returns>
    public virtual DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) =>
        throw new NotSupportedException($"{GetType().Name} has no database form.");
}
