using Larasharp.Framework.Events;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail;

/// <summary>Delivers a queued standalone <see cref="Email"/> through the default or named mailer.</summary>
public sealed class SendEmailJob : Job
{
    /// <summary>Gets the email message to send.</summary>
    public required Email Email { get; init; }

    /// <summary>Gets the optional named mailer, or null for the default mailer.</summary>
    public string? Mailer { get; init; }

    /// <summary>Gets optional retry attempts override for queued mailables.</summary>
    public int? AttemptLimit { get; init; }

    /// <summary>Gets optional unhandled exception limit for queued mailables.</summary>
    public int? ExceptionLimit { get; init; }

    /// <summary>Gets optional per-attempt timeout in seconds.</summary>
    public int? AttemptTimeoutSeconds { get; init; }

    /// <summary>Gets a value indicating whether a timeout fails immediately.</summary>
    public bool FailImmediatelyOnTimeout { get; init; }

    /// <summary>Gets optional retry backoff delays in milliseconds.</summary>
    public IReadOnlyList<long>? RetryBackoffMs { get; init; }

    /// <summary>Gets optional UTC retry deadline.</summary>
    public DateTimeOffset? RetryDeadline { get; init; }

    protected override int? Tries => AttemptLimit;

    protected override int? MaxExceptions => ExceptionLimit;

    protected override TimeSpan? Timeout =>
        AttemptTimeoutSeconds is { } s ? TimeSpan.FromSeconds(s) : null;

    protected override bool FailOnTimeout => FailImmediatelyOnTimeout;

    protected override IReadOnlyList<TimeSpan>? Backoff =>
        RetryBackoffMs is { Count: > 0 } items ? [.. items.Select(static value => TimeSpan.FromMilliseconds(value))] : null;

    protected override DateTimeOffset? RetryUntil(DateTimeOffset now) => RetryDeadline;

    /// <inheritdoc />
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var transport = ResolveTransport(context.Services);
        return transport.SendAsync(Email, cancellationToken);
    }

    internal static SendEmailJob Create(
        Email email,
        string? mailer,
        ShouldQueueAttribute? queueOptions,
        IReadOnlyList<TimeSpan>? backoff,
        DateTimeOffset? retryUntil)
    {
        long[]? backoffMs = null;
        if (backoff is { Count: > 0 })
        {
            backoffMs = new long[backoff.Count];
            for (var i = 0; i < backoff.Count; i++)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(backoff[i], TimeSpan.Zero, nameof(backoff));
                backoffMs[i] = (long)Math.Ceiling(backoff[i].TotalMilliseconds);
            }
        }
        return new()
        {
            Email = email,
            Mailer = mailer,
            AttemptLimit = queueOptions?.Tries >= 0 ? queueOptions.Tries : null,
            ExceptionLimit = queueOptions?.MaxExceptions > 0 ? queueOptions.MaxExceptions : null,
            AttemptTimeoutSeconds = queueOptions?.TimeoutSeconds > 0 ? queueOptions.TimeoutSeconds : null,
            FailImmediatelyOnTimeout = queueOptions?.FailOnTimeout ?? false,
            RetryBackoffMs = backoffMs,
            RetryDeadline = retryUntil,
        };
    }

    private IMailTransport ResolveTransport(IServiceProvider? services)
    {
        if (services?.GetService<IMailManager>() is { } manager)
            return manager.Mailer(Mailer);
        if (Mailer is not null)
            return services?.GetKeyedService<IMailTransport>(Mailer)
                ?? throw new ArgumentException($"Unknown mailer '{Mailer}'.");
        return services?.GetService<IMailTransport>()
            ?? throw new InvalidOperationException("Sending queued email requires IMailTransport to be registered.");
    }
}
