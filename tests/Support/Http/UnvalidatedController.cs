using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class UnvalidatedController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPost("/test-unvalidated")]
    public IActionResult Unvalidated(Charge charge) => Ok(charge);
}
