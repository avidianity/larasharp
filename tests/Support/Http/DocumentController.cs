using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class DocumentController(Lazy<Task<string>> document) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet(TestRoutes.Document)]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<IActionResult> Published() => Content(await document.Value.ConfigureAwait(false), "application/json");
}
