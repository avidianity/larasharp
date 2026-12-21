using Larasharp.Framework.Http.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1/auth-test")]
internal sealed class AuthorizationEndpointController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("reports")]
    [Can("view-reports")]
    public OkObjectResult Reports() => Ok(new { actor = Gate.Actor.Name });

    [HttpPost("invoices")]
    [Can("create", typeof(InvoiceResource))]
    public OkObjectResult CreateInvoice() => Ok(new { created = true });

    [HttpGet("invoices/{owner}")]
    public async Task<OkObjectResult> ReadInvoice(string owner, CancellationToken cancellationToken)
    {
        await AuthorizeAsync("view", new InvoiceResource(owner), cancellationToken).ConfigureAwait(false);
        return Ok(new { owner });
    }

    [HttpGet("inline")]
    public async Task<OkObjectResult> InlineCheck(CancellationToken cancellationToken)
    {
        await AuthorizeAsync("view-reports", cancellationToken).ConfigureAwait(false);
        await AuthorizeAsync<InvoiceResource>("viewAny", cancellationToken).ConfigureAwait(false);
        return Ok(new { ok = true });
    }

    internal sealed record InvoiceResource(string Owner);
}
