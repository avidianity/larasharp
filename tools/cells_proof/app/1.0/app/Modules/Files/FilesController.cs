using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Microsoft.AspNetCore.Mvc;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

namespace Shop.App.Modules.Files;

internal sealed class FilesController(StorageDisk disk, ApplicationOptions options) : Controller
{
    [Auth]
    [HttpPut("uploads/{name}")]
    public async Task<IActionResult> Upload(string name, CancellationToken cancellationToken)
    {
        await disk.PutAsync($"uploads/{name}", Request.Body, cancellationToken: cancellationToken);
        return Ok(new { link = disk.TemporaryUrl($"uploads/{name}", TimeSpan.FromHours(1)) });
    }

    [HttpGet("files/{**path}")]
    public Task Download() => SignedDownload.DownloadAsync(HttpContext, disk, options);
}
