using Larasharp.Framework.Tenancy.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Gives answers that caches and browsers would keep.</summary>
[Route("/shared")]
internal sealed class SharedHostController(ITenancy tenancy) : Larasharp.Framework.Http.Controllers.Controller
{
    private string Unique => $"{tenancy.Required.Code}:{Guid.NewGuid():N}";

    [HttpGet("public")]
    public string Public()
    {
        Response.Headers.CacheControl = "public, max-age=60, s-maxage=600";
        Response.Headers.Vary = "Accept-Language, origin";
        return tenancy.Required.Code;
    }

    [HttpGet("no-store")]
    public string NoStore()
    {
        Response.Headers.CacheControl = "no-store";
        return tenancy.Required.Code;
    }

    [HttpGet("response-cache")]
    [ResponseCache(Duration = 60, Location = ResponseCacheLocation.Any, VaryByHeader = "Accept-Language")]
    public string ResponseCached() => Unique;

    [HttpGet("output-cache")]
    [OutputCache(Duration = 60)]
    public string OutputCached() => Unique;

    /// <summary>Sets a cookie directly, next to the encrypted one that it queues.</summary>
    [HttpGet("cookies")]
    public string SetCookies()
    {
        Cookies.Queue("tenant", tenancy.Required.Code);
        Response.Headers.Append("Set-Cookie", $"plain={tenancy.Required.Code}=1; path=/; HttpOnly");
        return tenancy.Required.Code;
    }

    [HttpGet("cookies/value")]
    public string ReadCookies() => $"{Request.Cookies["tenant"] ?? "none"}|{Request.Headers.Cookie}";
}
