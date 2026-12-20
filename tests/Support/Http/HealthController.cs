using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Tests.Support.Http;

internal sealed class HealthController(IOptions<HttpOptions> options) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/health")]
    public HealthResponse Health() => new("ok", options.Value.BuildVersion);

    [HttpGet("/health/ready")]
    public async Task<IActionResult> Ready(HealthCheckService checks, CancellationToken token)
    {
        var (healthy, report) = await ReadinessCheck.CheckAsync(checks, options.Value, token).ConfigureAwait(false);
        return healthy ? Ok(report) : StatusCode(StatusCodes.Status503ServiceUnavailable, report);
    }
}
