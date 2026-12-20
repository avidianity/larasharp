using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Framework.Foundation;

internal sealed class DriverHealthCheck<T>(T driver) : IHealthCheck where T : class
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await DriverLifecycle.InitializeAsync(driver, cancellationToken).ConfigureAwait(false);
        return driver is IHealthCheck check
            ? await check.CheckHealthAsync(context, cancellationToken).ConfigureAwait(false)
            : HealthCheckResult.Healthy();
    }
}
