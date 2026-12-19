using Larasharp.Framework.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Framework.Filesystem;

internal sealed class FilesystemHealthCheck(IServiceProvider services, ApplicationOptions options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var driver = services.GetRequiredKeyedService<IFilesystemDriver>(options.Storage.Disk);
        return driver is IHealthCheck check
            ? check.CheckHealthAsync(context, cancellationToken)
            : Task.FromResult(HealthCheckResult.Healthy());
    }
}
