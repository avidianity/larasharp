using Larasharp.Platform;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Host.Http;

/// <summary>The readiness report: overall status, build version and each dependency check.</summary>
internal sealed record Readiness(string Status, string Version, IReadOnlyDictionary<string, string> Checks);

/// <summary>
/// Public health routes. <c>/health</c> answers while the process runs;
/// <c>/health/ready</c> runs every registered dependency check and answers 503 when one fails.
/// </summary>
internal static class HealthEndpoints
{
    private const string Tag = "Health";

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/health", (IOptions<HttpOptions> options) => TypedResults.Ok(new Health("ok", options.Value.BuildVersion)))
            .AllowAnonymous()
            .WithTags(Tag);
        routes.MapGet("/health/ready", ReadyAsync).AllowAnonymous().WithTags(Tag);
    }

    /// <summary>Runs every dependency check and describes the outcome.</summary>
    public static async Task<(bool Healthy, Readiness Report)> CheckAsync(HealthCheckService checks, HttpOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(options);
        var report = await checks.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
        var healthy = report.Status == HealthStatus.Healthy;
        var entries = report.Entries
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(entry => entry.Key, entry => entry.Value.Status == HealthStatus.Healthy ? "ok" : "failed", StringComparer.Ordinal);
        return (healthy, new Readiness(healthy ? "ok" : "unavailable", options.BuildVersion, entries));
    }

    private static async Task<Results<Ok<Readiness>, JsonHttpResult<Readiness>>> ReadyAsync(
        HealthCheckService checks,
        IOptions<HttpOptions> options,
        CancellationToken cancellationToken)
    {
        var (healthy, report) = await CheckAsync(checks, options.Value, cancellationToken).ConfigureAwait(false);
        return healthy ? TypedResults.Ok(report) : TypedResults.Json(report, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
