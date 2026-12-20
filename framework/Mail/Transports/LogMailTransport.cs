using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Records a delivery event without disclosing the recipient or message.</summary>
public sealed class LogMailTransport(IServiceScopeFactory scopes) : IMailTransport
{
    public async Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        var scope = scopes.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        await log.WriteAsync(Severity.Info, "mail.logged", cancellationToken).ConfigureAwait(false);
    }
}
