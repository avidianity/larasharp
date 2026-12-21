using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class HardeningController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/v1/hardening/unthrottled")]
    [DisableThrottle]
    [Throttle("nonexistent")]
    public IActionResult Unthrottled() => Ok(new { ok = true });

    [HttpGet("/v1/hardening/client-ip")]
    public IActionResult ClientIpEcho() => Ok(new
    {
        ip = HttpContext.ClientIp(),
        request_id = HttpContext.RequestId(),
    });

    [HttpGet("/v1/hardening/gateway-timeout")]
    public IActionResult GatewayTimeout() => throw HttpException.GatewayTimeout(new TimeoutException(Request.Path));

    [HttpGet("/v1/hardening/bad-request")]
    public IActionResult BadRequestWithMessage() =>
        Request is not null ? throw HttpException.BadRequest("Invalid cursor range.", "bad_cursor") : NoContent();

    [HttpPost("/v1/hardening/idempotent-empty")]
    [Idempotent]
    public IActionResult IdempotentEmpty() => NoContent();

    [HttpPost("/v1/hardening/idempotent-required")]
    [Idempotent(required: true)]
    public IActionResult IdempotentRequired() => Ok(new { ok = true });

    [HttpPost("/v1/hardening/idempotent-unauth")]
    [Idempotent]
    public IActionResult IdempotentUnauth() =>
        Request is not null ? throw HttpException.Unauthenticated("Token expired.") : NoContent();

    [HttpPost("/v1/hardening/idempotent-status-401")]
    [Idempotent]
    public IActionResult IdempotentStatus401() => StatusCode(StatusCodes.Status401Unauthorized);

    [HttpPost("/v1/hardening/idempotent-status-403")]
    [Idempotent]
    public IActionResult IdempotentStatus403() => StatusCode(StatusCodes.Status403Forbidden);

    [HttpPost("/v1/hardening/idempotent-bad-gateway")]
    [Idempotent]
    public IActionResult IdempotentBadGateway() =>
        Request is not null ? throw HttpException.BadGateway(new InvalidOperationException("upstream down")) : NoContent();

    [HttpGet("/v1/hardening/controller-helpers")]
    public IActionResult ControllerHelpers([FromQuery] string? mode = null)
    {
        AbortIf(mode == "if-ex", HttpException.Conflict("duplicate_item", message: "Duplicate item."));
        AbortIf(mode == "if-status", StatusCodes.Status410Gone);
        AbortUnless(mode != "unless-ex", HttpException.Forbidden("Denied by policy."));
        AbortUnless(mode != "unless-status", StatusCodes.Status404NotFound);
        return Ok(new
        {
            request_id = RequestId,
            client_ip = ClientIp,
            bearer_token = BearerToken,
        });
    }
}
