using System.Text;

namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>Transcodes JSON responses produced by non-MVC endpoints to TOON when the request negotiates TOON.</summary>
internal sealed class NegotiationMiddleware : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (MediaTypes.Negotiate(context.Request) != ResponseFormat.Toon)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
        }

        MediaTypes.AppendVaryAccept(context.Response.Headers);
        if (buffer.Length == 0)
        {
            return;
        }

        await WriteBufferedAsync(context, buffer, original).ConfigureAwait(false);
    }

    private static Task WriteBufferedAsync(HttpContext context, MemoryStream buffer, Stream original)
    {
        var isHead = HttpMethods.IsHead(context.Request.Method);
        if (MediaTypes.IsJson(context.Response.ContentType))
        {
            var encoded = ToonCodec.EncodeJson(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
            var bytes = Encoding.UTF8.GetBytes(encoded);
            context.Response.ContentType = MediaTypes.ToonUtf8;
            context.Response.ContentLength = bytes.Length;
            return isHead
                ? Task.CompletedTask
                : original.WriteAsync(bytes, context.RequestAborted).AsTask();
        }

        if (isHead)
        {
            return Task.CompletedTask;
        }

        buffer.Position = 0;
        return buffer.CopyToAsync(original, context.RequestAborted);
    }
}
