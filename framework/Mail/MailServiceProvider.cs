using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Mail;

/// <summary>Selects a named email transport independently of notification channels.</summary>
public sealed class MailServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.TryAddKeyedSingleton<IMailTransport>("array", (provider, _) =>
            new ArrayMailTransport { Scopes = provider.GetRequiredService<IServiceScopeFactory>() });
        services.TryAddKeyedSingleton<IMailTransport, LogMailTransport>("log");
        DeliveryClient.Register(services, "sendgrid");
        services.TryAddKeyedSingleton<IMailTransport>("smtp", (provider, _) =>
        {
            var mail = provider.GetRequiredService<ApplicationOptions>().Mail;
            return new SmtpMailTransport(
                mail.Smtp ?? throw new InvalidOperationException("MAIL_HOST"),
                mail.From ?? throw new InvalidOperationException("MAIL_FROM_ADDRESS"))
            { Scopes = provider.GetRequiredService<IServiceScopeFactory>() };
        });
        services.TryAddKeyedSingleton<IMailTransport>("sendgrid", (provider, _) =>
        {
            var mail = provider.GetRequiredService<ApplicationOptions>().Mail;
            return new SendGridMailTransport(
                provider.GetRequiredKeyedService<HttpClient>("sendgrid"),
                mail.SendGridApiKey ?? throw new InvalidOperationException("SENDGRID_API_KEY"),
                mail.From ?? throw new InvalidOperationException("MAIL_FROM_ADDRESS"))
            { Scopes = provider.GetRequiredService<IServiceScopeFactory>() };
        });
        services.TryAddSingleton(provider => provider.GetRequiredKeyedService<IMailTransport>(
            provider.GetRequiredService<ApplicationOptions>().Mail.Mailer));
        services.TryAddScoped<IMailManager, MailManager>();
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetRequiredService<IMailTransport>();
        return Task.CompletedTask;
    }
}
