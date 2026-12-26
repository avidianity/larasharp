using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Tenancy.Contracts;
using Microsoft.AspNetCore.Mvc;
using Shop.App.Support;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

namespace Shop.App.Modules.Sessions;

[Route("session")]
internal sealed class SessionsController(IAuthManager auth, ITenancy tenancy) : Controller
{
    [HttpPost("{user}")]
    public async Task<IActionResult> Create(string user, CancellationToken cancellationToken)
    {
        var issued = await auth.IssueAsync(new AuthUser(user), cancellationToken: cancellationToken);
        return Ok(new { token = issued.AccessToken });
    }

    [Auth]
    [HttpGet]
    public IActionResult Read() => Ok(new { user = auth.Id, tenant = tenancy.Required.Code, cell = Journal.Cell });

    [Auth]
    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken cancellationToken)
    {
        await auth.RevokeAsync(HttpContext.Request.Headers.Authorization.ToString()["Bearer ".Length..], cancellationToken: cancellationToken);
        return Ok(new { revoked = true });
    }
}
