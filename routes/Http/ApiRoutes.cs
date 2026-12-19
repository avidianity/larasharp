using Larasharp.Platform.Configuration;
using Larasharp.Platform.Filesystem;

namespace Larasharp.Host.Routes.Http;

internal static class ApiRoutes
{
    /// <summary>Maps the application's versioned routes. Each module adds its own group here.</summary>
    internal static void MapVersioned(RouteGroupBuilder v1) => ArgumentNullException.ThrowIfNull(v1);

    internal static void MapDownloads(WebApplication app) =>
        app.MapGet("/files/{**path}", DownloadAsync).ExcludeFromDescription();

    private static async Task DownloadAsync(HttpContext context, StorageDisk disk, ApplicationOptions options)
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
