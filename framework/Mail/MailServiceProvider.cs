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
        services.TryAddSingleton(provider => BuildGlobals(provider.GetRequiredService<ApplicationOptions>().Mail));
        services.TryAddKeyedSingleton<IMailTransport>("array", (provider, _) =>
            AttachContext(provider, new ArrayMailTransport()));
        services.TryAddKeyedSingleton<IMailTransport>("log", (provider, _) =>
            AttachContext(provider, new LogMailTransport(provider.GetRequiredService<IServiceScopeFactory>())));
        DeliveryClient.Register(services, "sendgrid");
        services.TryAddKeyedSingleton<IMailTransport>("smtp", (provider, _) =>
        {
            var mail = provider.GetRequiredService<ApplicationOptions>().Mail;
            return AttachContext(provider, new SmtpMailTransport(
                mail.Smtp ?? throw new InvalidOperationException("MAIL_HOST"),
                mail.From ?? throw new InvalidOperationException("MAIL_FROM_ADDRESS"),
                mail.FromName));
        });
        services.TryAddKeyedSingleton<IMailTransport>("sendgrid", (provider, _) =>
        {
            var mail = provider.GetRequiredService<ApplicationOptions>().Mail;
            return AttachContext(provider, new SendGridMailTransport(
                provider.GetRequiredKeyedService<HttpClient>("sendgrid"),
                mail.SendGridApiKey ?? throw new InvalidOperationException("SENDGRID_API_KEY"),
                mail.From ?? throw new InvalidOperationException("MAIL_FROM_ADDRESS"),
                mail.FromName));
        });
        services.TryAddKeyedSingleton<IMailTransport>("failover", (provider, _) =>
        {
            var names = provider.GetRequiredService<ApplicationOptions>().Mail.FailoverMailers;
            return new FailoverMailTransport(ResolvePool(provider, names, "MAIL_FAILOVER_MAILERS"));
        });
        services.TryAddKeyedSingleton<IMailTransport>("roundrobin", (provider, _) =>
        {
            var names = provider.GetRequiredService<ApplicationOptions>().Mail.RoundRobinMailers;
            return new RoundRobinMailTransport(ResolvePool(provider, names, "MAIL_ROUNDROBIN_MAILERS"));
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

    private static MailGlobals BuildGlobals(MailOptions mail)
    {
        var globals = new MailGlobals();
        if (mail.From is not null)
            globals.AlwaysFrom(mail.From, mail.FromName);
        if (mail.AlwaysReplyTo is not null)
            globals.AlwaysReplyTo(mail.AlwaysReplyTo);
        if (mail.AlwaysTo is not null)
            globals.AlwaysTo(mail.AlwaysTo);
        return globals;
    }

    private static TTransport AttachContext<TTransport>(IServiceProvider provider, TTransport transport)
        where TTransport : MailTransport
    {
        transport.Scopes = provider.GetRequiredService<IServiceScopeFactory>();
        transport.Globals = provider.GetRequiredService<MailGlobals>();
        return transport;
    }

    private static IMailTransport[] ResolvePool(IServiceProvider provider, IReadOnlyList<string> names, string setting)
    {
        if (names.Count == 0)
            throw new InvalidOperationException(setting);
        return [.. names.Select(provider.GetRequiredKeyedService<IMailTransport>)];
    }
}
