using Larasharp.Framework.Http;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.OpenApi;

public static class PublishedContract
{
    public static async Task<string> PublishAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var contract = await Contract.GenerateAsync(services, cancellationToken).ConfigureAwait(false);
        var version = services.GetRequiredService<IOptions<HttpOptions>>().Value.BuildVersion;
        return Contract.Serialize(Contract.Publish(contract, version));
    }
}
