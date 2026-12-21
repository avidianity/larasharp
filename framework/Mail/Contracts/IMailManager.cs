using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail.Contracts;

/// <summary>Resolves named mail transports and dispatches or queues email.</summary>
public interface IMailManager
{
    /// <summary>Gets the configured default mailer name.</summary>
    string DefaultMailer { get; }

    /// <summary>Gets global mail defaults and safety overrides (<c>alwaysTo</c>, <c>alwaysFrom</c>, <c>alwaysReplyTo</c>).</summary>
    MailGlobals Globals { get; }

    /// <summary>Resolves a named mailer, or the default mailer when <paramref name="name"/> is null.</summary>
    IMailTransport Mailer(string? name = null);

    /// <summary>Sends an email immediately using the default mailer.</summary>
    Task SendAsync(Email email, CancellationToken cancellationToken);

    /// <summary>Sends a mailable immediately, or queues it automatically when decorated with <c>[ShouldQueue]</c>.</summary>
    Task SendAsync(IMailable mailable, CancellationToken cancellationToken);

    /// <summary>Queues an email for background delivery using the default mailer.</summary>
    Task<bool> QueueAsync(Email email, CancellationToken cancellationToken);

    /// <summary>Queues an email for background delivery with explicit queue options and optional named mailer.</summary>
    Task<bool> QueueAsync(Email email, DispatchOptions options, string? mailer, CancellationToken cancellationToken);

    /// <summary>Queues a mailable for background delivery with optional queue options and named mailer.</summary>
    Task<bool> QueueAsync(IMailable mailable, DispatchOptions? options = null, string? mailer = null, CancellationToken cancellationToken = default);

    /// <summary>Queues an email for delayed background delivery.</summary>
    Task<bool> LaterAsync(TimeSpan delay, Email email, string? mailer = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        return QueueAsync(email, new DispatchOptions { Delay = delay }, mailer, cancellationToken);
    }

    /// <summary>Queues a mailable for delayed background delivery.</summary>
    Task<bool> LaterAsync(TimeSpan delay, IMailable mailable, string? mailer = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        return QueueAsync(mailable, new DispatchOptions { Delay = delay }, mailer, cancellationToken);
    }
}
