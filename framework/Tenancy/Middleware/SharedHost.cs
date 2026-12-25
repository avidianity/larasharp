using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Resolvers;
using Microsoft.AspNetCore.ResponseCaching;
using Microsoft.Net.Http.Headers;

namespace Larasharp.Framework.Tenancy.Middleware;

/// <summary>Keeps the answers of a host that serves all tenants out of shared caches, and explains a request that names no tenant.</summary>
internal sealed class SharedHost(TenancyOptions options)
{
    private readonly string[] sources =
        options.Header is { } header ? [HeaderNames.Authorization, HeaderNames.Origin, header] : [HeaderNames.Authorization, HeaderNames.Origin];

    /// <summary>Prepares the response before the tenant is known, so that errors are covered too.</summary>
    internal void KeepOutOfCaches(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            ProtectFromCaches(context.Response.Headers);
            return Task.CompletedTask;
        });
        if (context.Features.Get<IResponseCachingFeature>() is not null)
            throw new InvalidOperationException("UseResponseCaching must come after UseTenancy, because one cached answer would reach every tenant.");
        // The response cache of ASP.NET Core has only the address in its key. This keeps it from storing the answer.
        context.Request.Headers.Append(HeaderNames.CacheControl, CacheControlHeaderValue.NoStoreString);
    }

    /// <summary>Answers a request that names no tenant. A bad token gets the answer of a guard, whether or not its tenant exists.</summary>
    internal HttpException MissingTenant(HttpRequest request)
    {
        if (TenantSources.FindBearerToken(request.Headers) is not null)
            return HttpException.Unauthenticated("Unauthenticated.", challenge: "Bearer");
        if (HttpMethods.IsOptions(request.Method) && request.Headers.ContainsKey(HeaderNames.AccessControlRequestMethod))
            return Refuse("A CORS preflight request names no tenant. Call UseCors before UseTenancy.");
        var header = options.Header is { } name ? $", or send the code of the tenant in the header '{name}'" : string.Empty;
        return Refuse($"This address serves all tenants, and the request names none. Send an access token, call from a page on a hostname of the tenant{header}.");
    }

    private static HttpException Refuse(string message) => HttpException.BadRequest(message, "tenant_required");

    /// <summary>Names the sources of the tenant in <c>Vary</c>, and allows only the browser to store, because many shared caches ignore <c>Vary</c>.</summary>
    private void ProtectFromCaches(IHeaderDictionary headers)
    {
        var present = headers.GetCommaSeparatedValues(HeaderNames.Vary);
        if (!present.Contains("*", StringComparer.Ordinal))
            headers.Append(HeaderNames.Vary, sources.Except(present, StringComparer.OrdinalIgnoreCase).ToArray());

        if (!CacheControlHeaderValue.TryParse(headers.CacheControl.ToString(), out var control))
            control = new CacheControlHeaderValue();
        control.Public = false;
        control.SharedMaxAge = null;
        control.Private = true;
        headers.CacheControl = control.ToString();
    }
}
