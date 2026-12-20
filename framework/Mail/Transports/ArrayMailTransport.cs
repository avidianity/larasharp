using Larasharp.Framework.Mail.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Captures outgoing email in memory without sending it.</summary>
public sealed class ArrayMailTransport : IMailTransport
{
    private readonly ConcurrentQueue<Email> sent = new();

    public IReadOnlyList<Email> Sent => sent.ToArray();

    public Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        cancellationToken.ThrowIfCancellationRequested();
        sent.Enqueue(email);
        return Task.CompletedTask;
    }
}
