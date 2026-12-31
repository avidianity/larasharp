using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>Transcodes JSON responses produced by non-MVC endpoints to TOON when the request negotiates TOON.</summary>
internal sealed class NegotiationMiddleware(IOptions<HttpOptions> options) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var format = MediaTypes.Negotiate(context.Request);
        context.Response.OnStarting(() =>
        {
            if (MediaTypes.IsJson(context.Response.ContentType)
                || (format == ResponseFormat.Toon && MediaTypes.IsToon(context.Response.ContentType)))
            {
                MediaTypes.AppendVaryAccept(context.Response.Headers);
            }
            return Task.CompletedTask;
        });

        if (format != ResponseFormat.Toon)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var original = context.Response.Body;
        var buffer = new NegotiationBufferStream(original, context.Response, options.Value.MaxNegotiationBufferBytes);
        await using var lifetime = buffer.ConfigureAwait(false);
        context.Response.Body = buffer;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
        }

        if (!context.Response.HasStarted)
            MediaTypes.AppendVaryAccept(context.Response.Headers);

        await WriteBufferedAsync(context, buffer, original).ConfigureAwait(false);
    }

    private static Task WriteBufferedAsync(HttpContext context, NegotiationBufferStream buffer, Stream original)
    {
        var isHead = HttpMethods.IsHead(context.Request.Method);
        if (!context.Response.HasStarted && buffer.HasBufferedJson && TryEncodeToon(buffer.BufferedSpan, out var bytes))
        {
            context.Response.ContentType = MediaTypes.ToonUtf8;
            context.Response.ContentLength = bytes.Length;
            return isHead
                ? Task.CompletedTask
                : original.WriteAsync(bytes, context.RequestAborted).AsTask();
        }

        return isHead
            ? Task.CompletedTask
            : buffer.FlushUnconvertedAsync(context.RequestAborted);
    }

    private static bool TryEncodeToon(ReadOnlySpan<byte> buffered, out byte[] bytes)
    {
        try
        {
            bytes = Encoding.UTF8.GetBytes(ToonCodec.EncodeJson(buffered));
            return true;
        }
        catch (JsonException)
        {
            bytes = [];
            return false;
        }
    }
}
