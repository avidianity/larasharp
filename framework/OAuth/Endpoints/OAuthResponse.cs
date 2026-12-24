using Larasharp.Framework.OAuth.Exceptions;
using System.Buffers;
using System.Text.Json;

namespace Larasharp.Framework.OAuth.Endpoints;

/// <summary>Writes the JSON responses of the OAuth endpoints.</summary>
internal static class OAuthResponse
{
    /// <summary>Keeps responses out of every cache and turns protocol errors into error responses.</summary>
    internal static RequestDelegate Private(RequestDelegate handler) => async context =>
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        try
        {
            await handler(context).ConfigureAwait(false);
        }
        catch (OAuthException error)
        {
            if (error.Error == "invalid_client" && context.Request.Headers.Authorization.Count > 0)
                context.Response.Headers.WWWAuthenticate = "Basic realm=\"oauth\"";
            await WriteAsync(context, error.StatusCode, json =>
            {
                json.WriteString("error", error.Error);
                json.WriteString("error_description", error.Message);
            }).ConfigureAwait(false);
        }
    };

    internal static async Task WriteAsync(HttpContext context, int statusCode, Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            write(json);
            json.WriteEndObject();
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        context.Response.ContentLength = buffer.WrittenCount;
        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted).ConfigureAwait(false);
    }

    internal static void WriteStrings(this Utf8JsonWriter json, string name, IEnumerable<string> values)
    {
        json.WriteStartArray(name);
        foreach (var value in values)
            json.WriteStringValue(value);
        json.WriteEndArray();
    }
}
