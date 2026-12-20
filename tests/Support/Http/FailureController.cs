using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class FailureController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/v1/failure")]
    public IActionResult Failure() => throw new InvalidOperationException(Request.Path);
}
