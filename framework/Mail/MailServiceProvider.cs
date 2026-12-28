using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Mail;

/// <summary>Selects a named email transport independently of notification channels.</summary>
public sealed class MailServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddTelemetrySource(MailTelemetry.SourceName);
        services.AddDriverSetting<IMailTransport>("MAIL_MAILER");
        services.AddDriverSetting<IMailTransport>("MAIL_FAILOVER_MAILERS", list: true);
        services.AddDriverSetting<IMailTransport>("MAIL_ROUNDROBIN_MAILERS", list: true);
        services.AddSettings<MailSettings>();
        services.TryAddSingleton(provider => BuildGlobals(provider.GetRequiredService<MailSettings>()));
        services.TryAddKeyedSingleton<IMailTransport>("array", (provider, _) =>
            AttachContext(provider, new ArrayMailTransport()));
        services.TryAddKeyedSingleton<IMailTransport>("log", (provider, _) =>
            AttachContext(provider, new LogMailTransport(provider.GetRequiredService<IServiceScopeFactory>())));
        DeliveryClient.Register(services, "sendgrid");
        services.TryAddKeyedSingleton<IMailTransport>("smtp", (provider, _) =>
        {
            var mail = provider.GetRequiredService<MailSettings>();
            return AttachContext(provider, new SmtpMailTransport(
                mail.Smtp.Host.Length > 0 ? mail.Smtp : throw new InvalidOperationException("MAIL_HOST"),
                mail.From ?? throw new InvalidOperationException("MAIL_FROM_ADDRESS"),
                mail.FromName));
        });
        services.TryAddKeyedSingleton<IMailTransport>("sendgrid", (provider, _) =>
        {
            var mail = provider.GetRequiredService<MailSettings>();
            return AttachContext(provider, new SendGridMailTransport(
                provider.GetRequiredKeyedService<HttpClient>("sendgrid"),
                mail.SendGridApiKey ?? throw new InvalidOperationException("SENDGRID_API_KEY"),
                mail.From ?? throw new InvalidOperationException("MAIL_FROM_ADDRESS"),
                mail.FromName));
        });
        services.TryAddKeyedSingleton<IMailTransport>("failover", (provider, _) =>
        {
            var names = provider.GetRequiredService<MailSettings>().FailoverMailers;
            return new FailoverMailTransport(ResolvePool(provider, names, "MAIL_FAILOVER_MAILERS"));
        });
        services.TryAddKeyedSingleton<IMailTransport>("roundrobin", (provider, _) =>
        {
            var names = provider.GetRequiredService<MailSettings>().RoundRobinMailers;
            return new RoundRobinMailTransport(ResolvePool(provider, names, "MAIL_ROUNDROBIN_MAILERS"));
        });
        services.TryAddSingleton(static provider => Resolve(provider, "MAIL_MAILER", provider.GetRequiredService<MailSettings>().Mailer));
        services.TryAddScoped<IMailManager, MailManager>();
    }

    private static MailGlobals BuildGlobals(MailSettings mail)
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
        return [.. names.Select(name => Resolve(provider, setting, name))];
    }

    /// <summary>Checks the name here, because an application can replace the transport. <see cref="MailSettings"/> resolves it at startup.</summary>
    private static IMailTransport Resolve(IServiceProvider provider, string setting, string name)
    {
        provider.CheckDriver<IMailTransport>(setting, name);
        return provider.GetRequiredKeyedService<IMailTransport>(name);
    }

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        var mail = services.GetRequiredService<MailSettings>();
        issues.Check("MAIL_MAILER", services.GetService<IMailTransport>());
        CheckMailPool(services, "MAIL_FAILOVER_MAILERS", mail.Mailer == "failover" ? mail.FailoverMailers : [], issues);
        CheckMailPool(services, "MAIL_ROUNDROBIN_MAILERS", mail.Mailer == "roundrobin" ? mail.RoundRobinMailers : [], issues);
    }

    private static void CheckMailPool(
        IServiceProvider services,
        string setting,
        IReadOnlyList<string> names,
        ServerIssues issues)
    {
        foreach (var name in names)
            issues.Check(setting, services.GetKeyedService<IMailTransport>(name));
    }
}
