using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

namespace Larasharp.Tests.Feature.Http;

[Route("v1/test-cookies")]
[DisableThrottle]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by MVC controller activation in feature tests.")]
internal sealed class CookieTestController : Controller
{
    [HttpPost("set")]
    public IActionResult Set([FromQuery] string name, [FromQuery] string value)
    {
        QueueCookie(name, value, TimeSpan.FromMinutes(30));
        return Ok(new { queued = HasCookie(name) || Cookies.HasQueued(name) });
    }

    [HttpPost("set-direct")]
    public IActionResult SetDirect([FromQuery] string name, [FromQuery] string value)
    {
        Response.Cookies.Append(name, value, new CookieOptions { Path = "/", HttpOnly = true, SameSite = SameSiteMode.Lax });
        return Ok(new { ok = true });
    }

    [HttpGet("read")]
    public IActionResult Read([FromQuery] string name) =>
        Ok(new { exists = HasCookie(name), value = Cookie(name) });

    [HttpPost("forget")]
    public IActionResult Forget([FromQuery] string name)
    {
        ForgetCookie(name);
        return Ok(new { ok = true });
    }

    [HttpPost("error")]
    public IActionResult ErrorWithCookie([FromQuery] string name, [FromQuery] string value)
    {
        QueueCookie(name, value);
        throw HttpException.BadRequest("bad_request_with_cookie");
    }

    [HttpGet("stream")]
    public async Task StreamAsync([FromQuery] string name, [FromQuery] string value)
    {
        QueueCookie(name, value);
        Response.ContentType = "text/plain";
        await Response.WriteAsync("chunk-1\n", HttpContext.RequestAborted).ConfigureAwait(false);
        await Response.Body.FlushAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        await Response.WriteAsync("chunk-2\n", HttpContext.RequestAborted).ConfigureAwait(false);
    }

    [HttpGet("late-append")]
    public Task LateAppendAsync() =>
        RunAfterResponseStartedAsync(() => Response.Cookies.Append("too_late", "value"));

    [HttpPost("oversized")]
    public IActionResult Oversized()
    {
        QueueCookie("huge", new string('a', 3200));
        return Ok(new { ok = true });
    }

    [HttpGet("concurrent")]
    public async Task<IActionResult> ConcurrentAsync(
        [FromQuery] string value,
        [FromServices] CookieConcurrencyGate gate)
    {
        QueueCookie("req_cookie", value);
        await gate.SignalAndWaitAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        return Ok(new { value });
    }

    [HttpGet("jwt-me")]
    [Auth("jwt")]
    public IActionResult JwtMe() =>
        Ok(new { user_id = User.FindFirstValue(ClaimTypes.NameIdentifier) });

    [HttpPost("idempotent")]
    [Idempotent(required: true)]
    public IActionResult IdempotentAction([FromServices] CookieExecutionCounter counter)
    {
        var count = counter.Increment();
        QueueCookie("action_cookie", $"run-{count}");
        return Ok(new { count, seen = Cookie("client_state") });
    }

    [HttpPost("idempotent-oversized")]
    [Idempotent(required: true)]
    public IActionResult IdempotentOversizedAction([FromServices] CookieExecutionCounter counter)
    {
        var count = counter.Increment();
        QueueCookie("huge", new string('a', 3200));
        return Ok(new { count });
    }

    [HttpGet("late-queue")]
    public Task LateQueueAsync() =>
        RunAfterResponseStartedAsync(() => QueueCookie("too_late", "value"));

    [HttpPost("direct-jar-queue")]
    public IActionResult DirectJarQueue([FromServices] Larasharp.Framework.Http.Contracts.ICookieJar jar)
    {
        jar.Queue("direct_jar", "val");
        return Ok(new { ok = true });
    }

    [HttpGet("not-found-cookie")]
    public IActionResult NotFoundWithCookie()
    {
        QueueCookie("before_reexecute", "v1");
        return NotFound();
    }

    [HttpGet("reexecute-error")]
    public IActionResult ReexecuteError() =>
        Ok(new { seen = Cookie("session") });

    [HttpGet("not-found-shared")]
    public IActionResult NotFoundShared()
    {
        QueueCookie("shared", "from-action");
        return NotFound();
    }

    [HttpGet("reexecute-shared")]
    public IActionResult ReexecuteShared()
    {
        QueueCookie("shared", "from-reexecute");
        return Ok(new { ok = true });
    }

    [HttpGet("throw-for-scoped-handler")]
    public IActionResult ThrowForScopedHandler()
    {
        QueueCookie("orig_only", "from-orig");
        QueueCookie("shared", "from-orig");
        throw new InvalidOperationException("boom");
    }

    [HttpGet("scoped-error-handler")]
    public IActionResult ScopedErrorHandler()
    {
        QueueCookie("handler_only", "from-handler");
        QueueCookie("shared", "from-handler");
        return StatusCode(StatusCodes.Status500InternalServerError, new { handled = true });
    }

    [HttpGet("scoped-error-handler-direct-jar")]
    public IActionResult ScopedErrorHandlerDirectJar([FromServices] Larasharp.Framework.Http.Contracts.ICookieJar jar)
    {
        jar.Queue("reentry_direct", "attached-on-reentry");
        return StatusCode(StatusCodes.Status500InternalServerError, new { handled = true });
    }

    [HttpGet("scoped-error-handler-cookies-property")]
    public IActionResult ScopedErrorHandlerCookiesProperty()
    {
        Cookies.Queue("from_cookies_helper", "attached-by-helper");
        return StatusCode(StatusCodes.Status500InternalServerError, new { handled = true });
    }

    [HttpGet("throw-for-disposed-jar")]
    public IActionResult ThrowForDisposedJar()
    {
        QueueCookie("orig_only", "from-orig");
        QueueCookie("shared", "from-orig");
        QueueCookie("set_then_forget", "stale-value");
        ForgetCookie("forget_then_set");
        throw new InvalidOperationException("boom-disposed");
    }

    [HttpGet("scoped-error-handler-with-body")]
    public IActionResult ScopedErrorHandlerWithBody()
    {
        QueueCookie("handler_only", "from-handler");
        QueueCookie("shared", "from-handler");
        ForgetCookie("set_then_forget");
        QueueCookie("forget_then_set", "revived");
        return StatusCode(StatusCodes.Status500InternalServerError, new { handled = true });
    }

    [HttpGet("scoped-error-handler-no-body")]
    public IActionResult ScopedErrorHandlerNoBody()
    {
        QueueCookie("handler_only", "from-handler");
        QueueCookie("shared", "from-handler");
        ForgetCookie("set_then_forget");
        QueueCookie("forget_then_set", "revived");
        return StatusCode(StatusCodes.Status500InternalServerError);
    }

    [HttpGet("custom-jar-late")]
    public async Task CustomJarLateAsync([FromServices] Larasharp.Framework.Http.Contracts.ICookieJar jar)
    {
        jar.Queue("first", "ok");
        Response.ContentType = "text/plain";
        await Response.WriteAsync("started", HttpContext.RequestAborted).ConfigureAwait(false);
        await Response.Body.FlushAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        jar.Queue("late", "should-fail");
    }

    [HttpPost("custom-jar-oversized-helper")]
    public IActionResult CustomJarOversizedHelper()
    {
        QueueCookie("huge", new string('a', 3200));
        return Ok(new { ok = true });
    }

    [HttpPost("custom-jar-oversized-direct")]
    public IActionResult CustomJarOversizedDirect([FromServices] Larasharp.Framework.Http.Contracts.ICookieJar jar)
    {
        jar.Queue("huge", new string('a', 3200));
        return Ok(new { ok = true });
    }

    private async Task RunAfterResponseStartedAsync(Action lateAction)
    {
        Response.ContentType = "text/plain";
        await Response.WriteAsync("started", HttpContext.RequestAborted).ConfigureAwait(false);
        await Response.Body.FlushAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        try
        {
            lateAction();
            await Response.WriteAsync("|no-error", HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            await Response.WriteAsync($"|{ex.GetType().Name}:{ex.Message}", HttpContext.RequestAborted).ConfigureAwait(false);
        }
    }
}
