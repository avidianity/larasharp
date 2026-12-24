using Larasharp.Framework.OAuth.Exceptions;
using System.Text.Json;

namespace Larasharp.Framework.OAuth.Endpoints;

internal static class OAuthRequestBody
{
    /// <summary>Reads a JSON body. The content type is required because a plain HTML form cannot send it across sites.</summary>
    internal static async Task<JsonDocument> ReadJsonAsync(HttpContext context)
    {
        if (!context.Request.HasJsonContentType())
            throw OAuthException.InvalidRequest("Send the body as application/json.");
        try
        {
            return await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            throw OAuthException.InvalidRequest("The JSON body is malformed or too large.");
        }
    }
}
