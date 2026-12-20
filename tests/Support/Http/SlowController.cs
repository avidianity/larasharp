using Larasharp.Framework.Http.Idempotency;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class SlowController(Func<Task> wait) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPost("/v1/slow")]
    [Idempotent]
    public async Task<IActionResult> Slow()
    {
        await wait().ConfigureAwait(false);
        return Ok(1);
    }
}
