using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class DownloadController(StorageDisk disk, ApplicationOptions options) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/files/{**path}")]
    public Task Download() => SignedDownload.DownloadAsync(HttpContext, disk, options);
}
