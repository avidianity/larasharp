using Larasharp.Framework.OAuth;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Feature.Tenancy.OAuth;

internal sealed class TenantOrdersController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/api/orders")]
    [Scope("orders:read")]
    public string Read() => User.FindFirst("sub")!.Value;
}
