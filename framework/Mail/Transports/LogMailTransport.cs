using Larasharp.Framework.Logging;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Records a delivery event without disclosing the recipient or message.</summary>
public sealed class LogMailTransport : MailTransport
{
    public LogMailTransport(IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        Scopes = scopes;
    }

    private protected override Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken) =>
        services!.GetRequiredService<Log>().WriteAsync(Severity.Info, "mail.logged", cancellationToken);
}
