using System.Collections.Concurrent;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Captures outgoing email in memory without sending it.</summary>
public sealed class ArrayMailTransport : MailTransport
{
    private readonly ConcurrentQueue<Email> sent = new();

    public IReadOnlyList<Email> Sent => sent.ToArray();

    private protected override Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken)
    {
        sent.Enqueue(email);
        return Task.CompletedTask;
    }
}
