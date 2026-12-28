using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Tenancy.Routing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Reports the readiness of a release, and reads the database of a tenant.</summary>
internal sealed class ReleaseController(HealthCheckService checks, IOptions<HttpOptions> options, IServiceProvider services)
    : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/ready")]
    [HttpGet("/health/ready")]
    [HealthRoute]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        var (healthy, report) = await ReadinessCheck.CheckAsync(checks, options.Value, cancellationToken).ConfigureAwait(false);
        return healthy ? Ok(report) : StatusCode(StatusCodes.Status503ServiceUnavailable, report);
    }

    [HttpGet("/items")]
    public Task<IReadOnlyList<string>> Items(CancellationToken cancellationToken) =>
        services.GetRequiredService<IDatabaseConnection>().QueryAsync(
            SqlQuery.Raw("select name from items order by id"), static row => row.GetString(0), cancellationToken);
}
