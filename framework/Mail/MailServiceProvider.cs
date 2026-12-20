using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Mail;

/// <summary>Selects a named email transport independently of notification channels.</summary>
public sealed class MailServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.TryAddKeyedSingleton<IMailTransport, ArrayMailTransport>("array");
        services.TryAddKeyedSingleton<IMailTransport, LogMailTransport>("log");
        services.TryAddSingleton(provider => provider.GetRequiredKeyedService<IMailTransport>(
            provider.GetRequiredService<ApplicationOptions>().Mail.Mailer));
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetRequiredService<IMailTransport>();
        return Task.CompletedTask;
    }
}
