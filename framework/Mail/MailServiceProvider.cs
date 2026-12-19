using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Mail;

/// <summary>Selects the email transport configured by MAIL_MAILER.</summary>
public sealed class MailServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.TryAddSingleton<IMailTransport>(provider =>
            provider.GetRequiredService<ApplicationOptions>().Mail.Mailer switch
            {
                "array" => new ArrayMailTransport(),
                "log" => new LogMailTransport(provider.GetRequiredService<ILogger<LogMailTransport>>()),
                var name => throw new InvalidOperationException($"Unknown mail transport {name}."),
            });
    }
}
