using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Tests.Support.Notifications;

/// <summary>Registers the database notification store with a migration folder, as <c>NOTIFICATIONS_MIGRATION_FOLDER</c> does.</summary>
public sealed class NotificationsInFolder(string folder) : IServiceProviderModule
{
    public const string Tenant = "database/tenant/migrations";

    private readonly DatabaseNotificationServiceProvider inner = new();

    public void Register(IServiceCollection services)
    {
        inner.Register(services);
        services.Replace(ServiceDescriptor.Singleton(new DatabaseNotificationSettings { MigrationFolder = folder }));
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) => inner.BootAsync(services, cancellationToken);
}
