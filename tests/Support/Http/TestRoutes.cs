using Larasharp.App.Http.Endpoints;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Larasharp.Framework.Http;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Options;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.OpenApi;

namespace Larasharp.Tests.Support.Http;

internal static class TestRoutes
{
    internal const string Document = "/openapi/v1.json";

    internal static void Map(WebApplication app)
    {
        app.MapGet("/health", (IOptions<HttpOptions> options) => TypedResults.Ok(new HealthResponse("ok", options.Value.BuildVersion)));
        app.MapGet("/health/ready", (HealthCheckService checks, IOptions<HttpOptions> options, CancellationToken token) => HealthEndpoints.ReadyAsync(checks, options, token));
        var document = new Lazy<Task<string>>(() => ContractEndpoint.PublishAsync(app.Services));
        app.MapGet(Document, async () => Results.Text(await document.Value.ConfigureAwait(false), "application/json"))
            .ExcludeFromDescription();
    }

    internal static void Downloads(WebApplication app) => app.MapGet("/files/{**path}", (HttpContext context, StorageDisk disk, ApplicationOptions options) => SignedDownloadRoutes.DownloadAsync(context, disk, options));
}
