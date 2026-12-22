using Larasharp.Framework.Http.ContentNegotiation;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Http.Exceptions;

internal sealed class ErrorBodyResult(
    int statusCode,
    ErrorBody body,
    ResponseFormat format,
    bool plainText,
    JsonSerializerOptions serializerOptions) : IResult, IStatusCodeHttpResult
{
    int? IStatusCodeHttpResult.StatusCode => statusCode;

    public Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = statusCode;
        if (format == ResponseFormat.Toon || !plainText)
            MediaTypes.AppendVaryAccept(httpContext.Response.Headers);

        if (HttpMethods.IsHead(httpContext.Request.Method))
        {
            httpContext.Response.ContentType = ResolveContentType();
            return Task.CompletedTask;
        }

        if (format == ResponseFormat.Toon)
            return WriteBytesAsync(httpContext, ToonCodec.Encode(body, serializerOptions), MediaTypes.ToonUtf8);

        if (plainText)
            return WriteBytesAsync(httpContext, body.Message, "text/plain; charset=utf-8");

        return httpContext.Response.WriteAsJsonAsync(body, serializerOptions, httpContext.RequestAborted);
    }

    private string ResolveContentType() => format == ResponseFormat.Toon
        ? MediaTypes.ToonUtf8
        : plainText
            ? "text/plain; charset=utf-8"
            : MediaTypes.JsonUtf8;

    private static Task WriteBytesAsync(HttpContext httpContext, string content, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        httpContext.Response.ContentType = contentType;
        httpContext.Response.ContentLength = bytes.Length;
        return httpContext.Response.Body.WriteAsync(bytes, httpContext.RequestAborted).AsTask();
    }
}
