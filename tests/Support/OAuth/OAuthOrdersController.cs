using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.OAuth;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;

namespace Larasharp.Tests.Support.OAuth;

[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by ASP.NET Core MVC.")]
internal sealed class OAuthOrdersController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/api/orders")]
    [HttpGet("/tenant/api/orders")]
    [HttpGet("/café/orders")]
    [Scope("orders:read")]
    public IActionResult Read() => Ok(new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["user"] = User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
        ["client"] = User.OAuthClientId(),
        ["can_write"] = User.HasScope("orders:write"),
    });

    [HttpPost("/api/orders")]
    [Scope("orders:read")]
    [Scope("orders:write")]
    public IActionResult Write() => NoContent();

    [HttpGet("/files/list")]
    [Scope("orders:read")]
    public IActionResult Files() => NoContent();

    [HttpGet("/api/profile")]
    [HttpGet("/files/profile")]
    [Auth("oauth")]
    public IActionResult Profile() => NoContent();

    [HttpGet("/api/shared")]
    [Auth("jwt", "oauth")]
    public IActionResult Shared() => NoContent();

    [HttpGet("/internal/account")]
    [Auth("jwt")]
    public IActionResult Account() => NoContent();
}
