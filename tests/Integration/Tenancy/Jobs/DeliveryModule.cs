using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Records the tenant of every email, and keeps notifications in memory.</summary>
internal sealed class DeliveryModule : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var registry = (JobRegistry)services.Last(static service => service.ServiceType == typeof(JobRegistry)).ImplementationInstance!;
        registry.Add(typeof(DirectTenantListener), typeof(CommittedTenantListener), typeof(DirectTenantEvent), typeof(StoredTenantNotice));
        services.AddScoped(static provider => new DirectTenantListener(provider, provider.GetRequiredService<IDatabaseConnection>()));
        services.AddScoped(static provider => new CommittedTenantListener(provider, provider.GetRequiredService<IDatabaseConnection>()));
        services.AddSingleton<INotificationStore, MemoryNotificationStore>();
        services.AddSingleton<IMailTransport>(static provider => new RecordingMail(provider));
    }

    private sealed class RecordingMail(IServiceProvider services) : IMailTransport
    {
        public Task SendAsync(Email email, CancellationToken cancellationToken)
        {
            services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:mail {email.Subject}");
            return Task.CompletedTask;
        }
    }
}
