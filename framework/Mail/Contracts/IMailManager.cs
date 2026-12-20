using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail.Contracts;

/// <summary>Resolves named mail transports and dispatches or queues email.</summary>
public interface IMailManager
{
    /// <summary>Gets the configured default mailer name.</summary>
    string DefaultMailer { get; }

    /// <summary>Resolves a named mailer, or the default mailer when <paramref name="name"/> is null.</summary>
    IMailTransport Mailer(string? name = null);

    /// <summary>Sends an email immediately using the default mailer.</summary>
    Task SendAsync(Email email, CancellationToken cancellationToken);

    /// <summary>Queues an email for background delivery using the default mailer.</summary>
    Task<bool> QueueAsync(Email email, CancellationToken cancellationToken);

    /// <summary>Queues an email for background delivery with explicit queue options and optional named mailer.</summary>
    Task<bool> QueueAsync(Email email, DispatchOptions options, string? mailer, CancellationToken cancellationToken);
}
