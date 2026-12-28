using Larasharp.Framework.Authorization;
using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Http.Idempotency;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class FailureController : Larasharp.Framework.Http.Controllers.Controller
{
    public int Calls { get; private set; }

    [HttpGet("/v1/failure")]
    public IActionResult Failure() => throw new InvalidOperationException(Request.Path);

    [HttpGet("/v1/sync-failure")]
    public async Task<IActionResult> SyncFailure(CancellationToken cancellationToken)
    {
        var queue = HttpContext.RequestServices.GetRequiredService<Framework.Queue.QueueManager>();
        await queue.DispatchAsync(new Queue.FlakyJob { Name = "sync" }, cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    [HttpGet("/v1/denied")]
    public async Task<IActionResult> Denied(CancellationToken cancellationToken)
    {
        var access = new Access(new Actor("reader"), new Grants(), HttpContext.RequestServices);
        await access.DemandAsync("private-read", "private-resource", cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    [HttpPost("/v1/idempotent-denied")]
    [Idempotent]
    public async Task<IActionResult> IdempotentDenied(CancellationToken cancellationToken)
    {
        var access = new Access(new Actor("reader"), new Grants(), HttpContext.RequestServices);
        await access.DemandAsync("private-read", "private-resource", cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    [HttpPost("/v1/idempotent-crash")]
    [Idempotent]
    public IActionResult IdempotentCrash()
    {
        Calls++;
        throw new InvalidOperationException("unexpected failure");
    }

    [HttpGet("/v1/file-error")]
    public IActionResult FileError() => throw new UnauthorizedAccessException("private file " + Request.Path);

    private sealed class Grants : IGrants
    {
        public ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken) =>
            ValueTask.FromResult(true);
    }
}
