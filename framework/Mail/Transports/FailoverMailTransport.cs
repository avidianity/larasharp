using Larasharp.Framework.Mail.Contracts;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Delivers mail by trying configured transports in order until one succeeds.</summary>
public sealed class FailoverMailTransport : IMailTransport
{
    private readonly IMailTransport[] transports;

    public FailoverMailTransport(IReadOnlyList<IMailTransport> transports) =>
        this.transports = ValidateTransports(transports);

    /// <inheritdoc />
    public Task SendAsync(Email email, CancellationToken cancellationToken) =>
        SendFromAsync(transports, 0, email, "All failover mail transports failed.", cancellationToken);

    internal static IMailTransport[] ValidateTransports(IReadOnlyList<IMailTransport> transports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        if (transports.Count == 0)
            throw new ArgumentException("At least one mail transport is required.", nameof(transports));
        var copy = new IMailTransport[transports.Count];
        for (var i = 0; i < transports.Count; i++)
            copy[i] = transports[i] ?? throw new ArgumentNullException(nameof(transports), "Mail transports must not contain null entries.");
        return copy;
    }

    internal static async Task SendFromAsync(
        IMailTransport[] transports,
        int startIndex,
        Email email,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        MailValidator.Validate(email);
        cancellationToken.ThrowIfCancellationRequested();
        var errors = new List<Exception>(transports.Length);
        for (var offset = 0; offset < transports.Length; offset++)
        {
            var transport = transports[(startIndex + offset) % transports.Length];
            try
            {
                await transport.SendAsync(email, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException
                && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                errors.Add(exception);
            }
        }
        throw errors.Count == 1 ? errors[0] : new AggregateException(failureMessage, errors);
    }
}
