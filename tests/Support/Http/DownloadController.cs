using Larasharp.Framework.Filesystem;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

internal sealed class DownloadController(FilesystemManager files, StorageOptions options) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/files/{**path}")]
    public Task Download() => SignedDownload.DownloadAsync(HttpContext, files.Disk(), options);

    [HttpGet("/files/~array/{**path}")]
    public Task DownloadArray() => SignedDownload.DownloadAsync(HttpContext, files.Disk("array"), options);
}
