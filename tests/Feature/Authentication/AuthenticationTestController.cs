using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Http.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Feature.Authentication;

[Route("v1/authentication-test")]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by ASP.NET Core MVC.")]
internal sealed class AuthenticationTestController(IAuthManager auth, IGate injectedGate) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("me")]
    [Auth]
    public OkObjectResult Me() => Ok(new
    {
        id = auth.Id,
        sub = User.FindFirstValue(ClaimTypes.NameIdentifier),
        email = User.FindFirstValue("email"),
        is_admin = User.IsInRole("admin"),
        auth_type = User.Identity?.AuthenticationType,
    });

    [HttpGet("gate-ctor")]
    [Auth]
    public async Task<OkObjectResult> GateFromConstructor(CancellationToken cancellationToken) => Ok(new
    {
        actor = injectedGate.Actor.Name,
        allowed = await injectedGate.AllowsAsync("edit-posts", cancellationToken).ConfigureAwait(false),
    });

    [HttpPost("posts")]
    [Auth]
    [Can("edit-posts")]
    public OkObjectResult EditPost() => Ok(new
    {
        actor = Gate.Actor.Name,
        allowed = true,
    });

    [HttpGet("guest-only")]
    [Guest]
    public OkObjectResult GuestOnly() => Ok(new { guest = true });

    [HttpGet("api-key-only")]
    [Auth("api-key")]
    public OkObjectResult ApiKeyOnly() => Ok(new
    {
        id = auth.Id,
        auth_type = User.Identity?.AuthenticationType,
    });

    [HttpGet("multi-guard")]
    [Auth("jwt", "api-key")]
    public OkObjectResult MultiGuard() => Ok(new
    {
        id = auth.Id,
        auth_type = User.Identity?.AuthenticationType,
    });

    [HttpPost("logout")]
    [Auth("jwt")]
    public async Task<OkObjectResult> Logout(CancellationToken cancellationToken)
    {
        var raw = Request.Headers.Authorization.ToString()["Bearer ".Length..].Trim();
        await auth.RevokeAsync(raw, "jwt", cancellationToken).ConfigureAwait(false);
        return Ok(new { logged_out = true });
    }
}
