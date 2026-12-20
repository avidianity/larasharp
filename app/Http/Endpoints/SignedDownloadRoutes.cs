using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;

namespace Larasharp.App.Http.Endpoints;

internal static class SignedDownloadRoutes
{
    internal static void Map(WebApplication app) =>
        app.MapGet("/files/{**path}", DownloadAsync).ExcludeFromDescription();

    internal static async Task DownloadAsync(HttpContext context, StorageDisk disk, ApplicationOptions options)
    {
        var request = context.Request;
        var target = options.FileOrigin.GetLeftPart(UriPartial.Authority) + request.Path + request.QueryString;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var url))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        Stream? stream;
        try
        {
            stream = await disk.OpenUrlAsync(url, context.RequestAborted).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            stream = null;
        }
        if (stream is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await using var lifetime = stream.ConfigureAwait(false);
        context.Response.ContentType = "application/octet-stream";
        context.Response.Headers.ContentDisposition = "attachment";
        context.Response.Headers.CacheControl = "private, no-store";
        await stream.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }
}
