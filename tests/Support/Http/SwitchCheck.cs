using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Tests.Support.Http;

/// <summary>A dependency check whose result a test sets.</summary>
internal sealed class SwitchCheck(bool healthy) : IHealthCheck
{
    public bool Healthy { get; set; } = healthy;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(Healthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("down", new IOException("private-health-detail")));
}
