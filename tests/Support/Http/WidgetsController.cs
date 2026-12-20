using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Pagination;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1")]
internal sealed class WidgetsController(WidgetStore store) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("test-widgets")]
    public IActionResult Index(PageQuery page, MessageCatalog messages) =>
        Ok(PageFactory.Of(store.Ordered, widget => widget.Id, page, messages));

    [HttpGet("test-widgets/{widget:long:min(1)}")]
    public IActionResult Show(long widget) => Ok(store.Find(widget));

    [HttpPost("test-charges")]
    [Idempotent(required: true)]
    public IActionResult Charge(Charge charge)
    {
        store.CountHandled();
        throw HttpException.BadGateway();
    }

    [HttpPost("test-unavailable")]
    [Idempotent]
    public IActionResult Unavailable()
    {
        store.CountHandled();
        throw HttpException.ServiceUnavailable(TimeSpan.FromSeconds(120));
    }

    [HttpPost("test-sign-ins")]
    [Throttle("sign-in")]
    public IActionResult SignInUser() => NoContent();

    [HttpGet("test-slow")]
    public async Task<IActionResult> Slow()
    {
        store.SlowStarted.TrySetResult();
        await store.SlowGate.Task.ConfigureAwait(false);
        return Ok(new Widget(0, "slow", 1, null, []));
    }

    [HttpGet("test-scope")]
    public IActionResult Scope(ScopeProbe probe) => Ok(probe.GetHashCode());

    [HttpPost("test-widgets")]
    [Idempotent]
    public IActionResult Create(CreateWidget input)
    {
        store.CountHandled();
        var widget = store.Add(input.Name!, input.Quantity!.Value, input.Notes, input.Tags);
        return Created(new Uri("/v1/test-widgets/" + widget.Id, UriKind.Relative), widget);
    }

    [HttpPatch("test-widgets/{widget:long:min(1)}")]
    public IActionResult Update(long widget, UpdateWidget input)
    {
        store.CountHandled();
        var current = store.Find(widget);
        var updated = current with
        {
            Name = input.Name.IsSet ? input.Name.Value! : current.Name,
            Notes = input.Notes.IsSet ? input.Notes.Value : current.Notes,
            Quantity = input.Quantity.IsSet ? input.Quantity.Value : current.Quantity,
        };
        store.Save(updated);
        return Ok(updated);
    }

    [HttpGet("test-failures/{status:int}")]
    public IActionResult Fail(int status) => throw (status switch
    {
        401 => HttpException.Unauthenticated(),
        403 => HttpException.Forbidden(),
        404 => HttpException.NotFound(),
        409 => HttpException.Conflict(),
        422 => HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["name"] = ["The name field is required."],
            ["parts.0.sku"] = ["The sku field is required.", "The sku field format is invalid."],
        }),
        429 => HttpException.TooManyRequests(TimeSpan.FromSeconds(30)),
        502 => HttpException.BadGateway(),
        503 => HttpException.ServiceUnavailable(TimeSpan.FromSeconds(120)),
        _ => new InvalidOperationException("Sensitive detail: SELECT secret FROM vault at " + Request.Path),
    });
}
