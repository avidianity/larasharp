namespace Larasharp.Framework.Mail;

/// <summary>Logs outgoing email without sending it.</summary>
public sealed partial class LogMailTransport(ILogger<LogMailTransport> logger) : IMailTransport
{
    public Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        Write(logger, email.To, email.Subject, email.Body);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Mail to {To}: {Subject}\n{Body}")]
    private static partial void Write(ILogger logger, string to, string subject, string body);
}
