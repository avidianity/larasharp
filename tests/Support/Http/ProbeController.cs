using Microsoft.AspNetCore.Mvc;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Idempotency;

namespace Larasharp.Tests.Support.Http;

internal sealed class ProbeController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/probe/missing")]
    public IActionResult Missing() => NotFound();

    [HttpGet("/probe/pages")]
    public IActionResult Pages(Larasharp.Framework.Pagination.PageQuery page) =>
        Ok(new { page!.PerPage });

    [HttpPost("/probe/retry")]
    [Idempotent(required: true)]
    [Throttle("uploads")]
    public IActionResult Retry() => Ok(new { Trace = HttpContext.TraceIdentifier });

    [HttpPost("/probe/{itemId}")]
    public IActionResult Echo([FromRoute] ProbeInput route, [FromBody] ProbeInput body) =>
        Ok(new { RouteId = route?.ItemId, BodyId = body?.ItemId });
}
