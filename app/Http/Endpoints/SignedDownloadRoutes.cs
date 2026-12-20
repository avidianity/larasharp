using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;

namespace Larasharp.App.Http.Endpoints;

internal static class SignedDownloadRoutes
{
    internal static Task DownloadAsync(HttpContext context, StorageDisk disk, ApplicationOptions options) =>
        SignedDownload.DownloadAsync(context, disk, options);
}
