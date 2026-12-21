using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>Serializes MVC object results as <c>text/toon; charset=utf-8</c> when the request negotiates TOON.</summary>
internal sealed class ToonOutputFormatter : TextOutputFormatter
{
    private readonly JsonSerializerOptions jsonOptions;

    public ToonOutputFormatter(JsonSerializerOptions jsonOptions)
    {
        ArgumentNullException.ThrowIfNull(jsonOptions);
        this.jsonOptions = jsonOptions;
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse(MediaTypes.Toon));
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse(MediaTypes.ToonAlias));
        SupportedEncodings.Add(Encoding.UTF8);
    }

    public override bool CanWriteResult(OutputFormatterCanWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return MediaTypes.Negotiate(context.HttpContext.Request) == ResponseFormat.Toon
            && base.CanWriteResult(context);
    }

    public override void WriteResponseHeaders(OutputFormatterWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ContentType = MediaTypes.ToonUtf8;
        context.ContentTypeIsServerDefined = true;
        MediaTypes.AppendVaryAccept(context.HttpContext.Response.Headers);
        base.WriteResponseHeaders(context);
    }

    public override async Task WriteResponseBodyAsync(OutputFormatterWriteContext context, Encoding selectedEncoding)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(selectedEncoding);
        var bytes = selectedEncoding.GetBytes(ToonCodec.Encode(context.Object, jsonOptions));
        context.HttpContext.Response.ContentLength = bytes.Length;
        await context.HttpContext.Response.Body.WriteAsync(bytes, context.HttpContext.RequestAborted).ConfigureAwait(false);
    }
}
