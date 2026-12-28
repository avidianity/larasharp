using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Drivers;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Framework.Notifications;

/// <summary>Verifies that the central notifications table exists when notifications are stored in the central database.</summary>
internal sealed class DatabaseNotificationHealthCheck(IServiceProvider services) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var database = services.GetService<DatabaseOptions>();
        if (database is not null && !database.IsConfigured(services))
            return HealthCheckResult.Healthy();

        if (services.GetService<INotificationStore>() is not DatabaseNotificationStore store)
            return HealthCheckResult.Healthy();

        var settings = services.GetService<DatabaseNotificationSettings>() ?? new DatabaseNotificationSettings();
        if (!settings.IsCentralTable)
            return HealthCheckResult.Healthy();

        var problem = await store.CheckSchemaAsync(cancellationToken).ConfigureAwait(false);
        return problem is null
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy(SettingsError.Of("The table", problem).Message);
    }
}
