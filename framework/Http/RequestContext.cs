using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http;

/// <summary>
/// The first middleware: gives every request a new UUID v7 request ID and adds the request ID
/// and build version headers to every response, success or error.
/// </summary>
internal sealed class RequestContext(RequestDelegate next, IOptions<HttpOptions> options)
{
    /// <summary>The response header that carries the request ID.</summary>
    public const string RequestIdHeader = "X-Request-Id";

    /// <summary>The response header that prevents MIME-type sniffing.</summary>
    public const string ContentTypeOptionsHeader = "X-Content-Type-Options";

    public Task InvokeAsync(HttpContext context)
    {
        context.TraceIdentifier = Guid.CreateVersion7().ToString();
        context.Response.OnStarting(
            static state =>
            {
                var (context, options) = ((HttpContext, HttpOptions))state;
                context.Response.Headers[RequestIdHeader] = context.TraceIdentifier;
                context.Response.Headers[options.VersionHeader] = options.BuildVersion;
                context.Response.Headers[ContentTypeOptionsHeader] = "nosniff";
                return Task.CompletedTask;
            },
            (context, options.Value));
        return next(context);
    }
}
