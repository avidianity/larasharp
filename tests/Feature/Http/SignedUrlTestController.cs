using Larasharp.Framework.Http.Routing;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Feature.Http;

[Route("v1/signed")]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by MVC controller activation.")]
[SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "MVC actions are instance methods.")]
internal sealed class SignedUrlTestController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("protected")]
    [Signed]
    public IActionResult Protected([FromQuery] string? item) => Ok(new { ok = true, item });

    [HttpGet("relative")]
    [Signed(Relative = true)]
    public IActionResult Relative([FromQuery] string? doc) => Ok(new { relative = true, doc });

    [HttpGet("tracked")]
    [Signed(IgnoreQuery = ["utm_source"])]
    public IActionResult Tracked([FromQuery] string? campaign) => Ok(new { tracked = true, campaign });

    [HttpGet("manual")]
    public IActionResult Manual() => Ok(new
    {
        absolute = Request.HasValidSignature(),
        relative = Request.HasValidRelativeSignature(),
        ignoring = Request.HasValidSignatureWhileIgnoring("utm_source"),
        ignoring_relative = Request.HasValidRelativeSignatureWhileIgnoring("utm_source"),
    });
}
