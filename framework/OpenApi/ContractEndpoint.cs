using Larasharp.Framework.Http;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.OpenApi;

/// <summary>Serves the published contract of the running build at <c>/openapi/v1.json</c>.</summary>
internal static class ContractEndpoint
{
    public const string Route = "/openapi/" + ContractConventions.DocumentName + ".json";

    public static void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var published = new Lazy<Task<string>>(() => PublishAsync(routes.ServiceProvider));
        routes.MapGet(Route, async () => Results.Text(await published.Value.ConfigureAwait(false), "application/json"))
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    private static async Task<string> PublishAsync(IServiceProvider services)
    {
        var contract = await Contract.GenerateAsync(services, CancellationToken.None).ConfigureAwait(false);
        var version = services.GetRequiredService<IOptions<HttpOptions>>().Value.BuildVersion;
        return Contract.Serialize(Contract.Publish(contract, version));
    }
}
