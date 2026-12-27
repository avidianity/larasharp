using Larasharp.Framework.Foundation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Routing;

public static class ReadinessCheck
{
    /// <summary>Runs every dependency check and describes the outcome.</summary>
    public static async Task<(bool Healthy, Readiness Report)> CheckAsync(HealthCheckService checks, HttpOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(options);
        var report = await HealthProbe.RunAsync(checks, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var healthy = report.Status == HealthStatus.Healthy;
        var entries = report.Entries
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(
                entry => entry.Key,
                entry => entry.Value.Status switch
                {
                    HealthStatus.Healthy => "ok",
                    HealthStatus.Degraded => "degraded",
                    _ => "failed",
                },
                StringComparer.Ordinal);
        return (healthy, new Readiness(healthy ? "ok" : "unavailable", options.BuildVersion, entries));
    }

    public static async Task<Results<Ok<Readiness>, JsonHttpResult<Readiness>>> ReadyAsync(
        HealthCheckService checks,
        IOptions<HttpOptions> options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var (healthy, report) = await CheckAsync(checks, options.Value, cancellationToken).ConfigureAwait(false);
        return healthy ? TypedResults.Ok(report) : TypedResults.Json(report, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
