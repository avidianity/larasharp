using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace Larasharp.Tests.Support.Http;

internal sealed class TestHarnessController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/v1/harness/whoami")]
    public IActionResult WhoAmI()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var roles = User.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToArray();
        var tenant = User.FindFirstValue("tenant");
        return Ok(new
        {
            authenticated = User.Identity?.IsAuthenticated == true,
            user_id = id,
            roles,
            tenant,
            authorization = Request.Headers.Authorization.ToString(),
            custom = Request.Headers["X-Custom"].ToString(),
            query_tag = Request.Query["tag"].ToString(),
            query_page = Request.Query["page"].ToString(),
        });
    }

    [HttpGet("/v1/harness/status/{code:int}")]
    public IActionResult ReturnStatus(int code)
    {
        if (code == StatusCodes.Status302Found)
        {
            Response.Headers.Location = "/v1/harness/whoami";
        }
        return StatusCode(code);
    }

    [HttpGet("/v1/harness/text")]
    public IActionResult PlainText() => Content("hello plain world", "text/plain");

    [HttpGet("/v1/harness/long-text")]
    public IActionResult LongText() => Content(new string('z', 350), "text/plain");

    [HttpGet("/v1/harness/raw-toon")]
    public IActionResult RawToon() => Content("name: demo", Larasharp.Framework.Http.ContentNegotiation.MediaTypes.Toon);

    [HttpPut("/v1/harness/echo")]
    public IActionResult EchoPut([FromBody] Dictionary<string, object?> payload) => Ok(payload);

    [HttpDelete("/v1/harness/items/{id}")]
    public IActionResult DeleteItem(string id) => string.IsNullOrEmpty(id) ? NotFound() : NoContent();

    [HttpPost("/v1/harness/upload")]
    public async Task<IActionResult> Upload(IFormFile file, [FromForm] string label, CancellationToken cancellationToken)
    {
        var stream = file.OpenReadStream();
        await using (stream.ConfigureAwait(false))
        {
            using var reader = new StreamReader(stream);
            var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            return Created(new Uri("/v1/harness/upload", UriKind.Relative), new
            {
                file_name = file.FileName,
                label,
                content = text,
            });
        }
    }
}
