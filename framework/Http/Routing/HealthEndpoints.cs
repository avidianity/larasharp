using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Routing;

internal static class HealthEndpoints
{
    public static Task<Results<Ok<Readiness>, JsonHttpResult<Readiness>>> ReadyAsync(
        HealthCheckService checks, IOptions<HttpOptions> options, CancellationToken cancellationToken) =>
        ReadinessCheck.ReadyAsync(checks, options, cancellationToken);
}
