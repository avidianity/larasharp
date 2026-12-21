using Larasharp.Framework.Mail.Contracts;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Distributes outgoing mail across configured transports in round-robin order with automatic fallback.</summary>
public sealed class RoundRobinMailTransport : IMailTransport
{
    private readonly IMailTransport[] transports;
    private int cursor = -1;

    public RoundRobinMailTransport(IReadOnlyList<IMailTransport> transports) =>
        this.transports = FailoverMailTransport.ValidateTransports(transports);

    /// <inheritdoc />
    public Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        var start = (int)((uint)Interlocked.Increment(ref cursor) % (uint)transports.Length);
        return FailoverMailTransport.SendFromAsync(transports, start, email, "All round-robin mail transports failed.", cancellationToken);
    }
}
