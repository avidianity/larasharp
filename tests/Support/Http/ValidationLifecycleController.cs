using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1/lifecycle-test")]
internal sealed class ValidationLifecycleController(ICollection<string> trace) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPost]
    public OkObjectResult Handle(LifecycleOrderPayload payload)
    {
        trace.Add("action");
        return Ok(new { code = payload.Code });
    }

    internal sealed class LifecycleOrderPayload
    {
        public bool Authorized { get; set; }

        public string Code { get; set; } = string.Empty;
    }
}
