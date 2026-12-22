using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Filesystem;

public static class SignedDownload
{
    public static async Task DownloadAsync(HttpContext context, StorageDisk disk, ApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(options);
        var request = context.Request;
        var target = options.FileOrigin.GetLeftPart(UriPartial.Authority)
            + request.PathBase.ToUriComponent()
            + request.Path.ToUriComponent()
            + request.QueryString.ToUriComponent();
        if (!Uri.TryCreate(target, UriKind.Absolute, out var url))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var stream = await disk.OpenUrlAsync(url, context.RequestAborted).ConfigureAwait(false);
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
