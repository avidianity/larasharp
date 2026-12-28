using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Framework.Foundation.Drivers;

/// <summary>Adapts a package driver to a host health check.</summary>
public sealed class DriverHealthCheck<T>(T driver) : IHealthCheck where T : class
{
    private readonly T driver = driver ?? throw new ArgumentNullException(nameof(driver));

    /// <summary>Checks whether the driver is ready.</summary>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await DriverLifecycle.InitializeAsync(driver, cancellationToken).ConfigureAwait(false);
        return driver is IHealthCheck check
            ? await check.CheckHealthAsync(context, cancellationToken).ConfigureAwait(false)
            : HealthCheckResult.Healthy();
    }
}
