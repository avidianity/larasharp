using System.Collections.Concurrent;

namespace Larasharp.Framework.Mail;

/// <summary>Captures outgoing email in memory without sending it.</summary>
public sealed class ArrayMailTransport : IMailTransport
{
    private readonly ConcurrentQueue<Email> sent = new();

    public IReadOnlyList<Email> Sent => sent.ToArray();

    public Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        sent.Enqueue(email);
        return Task.CompletedTask;
    }
}
