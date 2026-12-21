using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Records a delivery event without disclosing the recipient or message.</summary>
public sealed partial class LogMailTransport : MailTransport
{
    public LogMailTransport(IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        Scopes = scopes;
    }

    private protected override Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken)
    {
        if (services?.GetService<IStructuredLog>() is { } structured)
            return structured.InfoAsync("mail.logged", cancellationToken);
        if (services?.GetService<ILogger<LogMailTransport>>() is { } logger)
        {
            Logged(logger);
            return Task.CompletedTask;
        }
        throw new InvalidOperationException("No logger is registered for LogMailTransport.");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "mail.logged")]
    private static partial void Logged(ILogger logger);
}
