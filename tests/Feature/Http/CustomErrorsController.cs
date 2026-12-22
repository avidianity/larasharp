using Larasharp.Framework.Foundation.Contracts;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Feature.Http;

[Route("v1/custom-errors")]
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Test-only exception types.")]
[SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "MVC actions are instance methods.")]
internal sealed class CustomErrorsController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("teapot")]
    [HttpHead("teapot")]
    public IActionResult Teapot() => throw new TeapotException("Short and stout.");

    [HttpGet("upstream")]
    public IActionResult Upstream() => throw new UpstreamOutageException("secret upstream error");

    [HttpGet("mapped")]
    public IActionResult Mapped() => throw new DomainMissingException("Order missing.");

    [HttpGet("render-result")]
    public IActionResult RenderResult() => throw new RenderedByResultException("from-result");

    [HttpGet("render-body")]
    public IActionResult RenderBody() => throw new RenderedByBodyException("from-body");

    [HttpGet("render-alias")]
    public IActionResult RenderAlias() => throw new RenderedByAliasException("from-alias");

    [HttpGet("self-text")]
    public IActionResult SelfText() => throw new SelfTextRenderableException("plain-self");

    [HttpGet("self-object")]
    public IActionResult SelfObject() => throw new SelfObjectRenderableException("obj-self");

    [HttpGet("replace")]
    public IActionResult Replace() => throw new ReplaceResponseException("replace");

    [HttpGet("force-json")]
    public IActionResult ForceJson() => throw new TeapotException("Forced JSON.");

    [HttpGet("suppressed")]
    public IActionResult Suppressed() => throw new SuppressedServerException("ignore me");

    [HttpGet("stopped")]
    public IActionResult Stopped() => throw new StoppedServerException("stop me");

    [HttpGet("warning")]
    public IActionResult Warning() => throw new WarningServerException("warn me");

    internal sealed class TeapotException(string message) : Exception(message), IHttpException
    {
        public int StatusCode => 418;
        public IReadOnlyDictionary<string, string>? Headers { get; } = new Dictionary<string, string> { ["X-Tea"] = "oolong" };
    }

    internal sealed class UpstreamOutageException(string message) : Exception(message), IHttpException
    {
        public int StatusCode => StatusCodes.Status503ServiceUnavailable;
        public IReadOnlyDictionary<string, string>? Headers { get; } = new Dictionary<string, string> { ["Retry-After"] = "45" };
    }

    internal sealed class DomainMissingException(string message) : Exception(message);

    internal sealed class RenderedByResultException(string message) : Exception(message);

    internal sealed class RenderedByBodyException(string message) : Exception(message);

    internal sealed class RenderedByAliasException(string message) : Exception(message);

    internal sealed class ReplaceResponseException(string message) : Exception(message);

    internal sealed class SuppressedServerException(string message) : Exception(message);

    internal sealed class StoppedServerException(string message) : Exception(message);

    internal sealed class WarningServerException(string message) : Exception(message);

    internal sealed class SelfTextRenderableException(string message) : Exception(message), IRenderableException
    {
        public object? Render(object context) => Message;
    }

    internal sealed class SelfObjectRenderableException(string message) : Exception(message), IRenderableException
    {
        public object? Render(object context) => new { detail = Message };
    }
}
