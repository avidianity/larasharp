using Larasharp.Framework.Http.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class UnknownLimiterController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/test-unknown")]
    [Throttle("missing")]
    public IActionResult Unknown() => NoContent();
}
