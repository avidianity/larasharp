using Larasharp.Framework.Http;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.OpenApi;

/// <summary>Generates the published OpenAPI JSON document stamped with <see cref="HttpOptions.BuildVersion"/>.</summary>
public static class PublishedContract
{
    /// <summary>Generates and serializes the default OpenAPI document with its build version extension.</summary>
    public static Task<string> PublishAsync(IServiceProvider services, CancellationToken cancellationToken = default) =>
        PublishAsync(services, documentName: null, cancellationToken);

    /// <summary>Generates and serializes a named OpenAPI document with its build version extension.</summary>
    public static async Task<string> PublishAsync(IServiceProvider services, string? documentName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var contract = await Contract.GenerateAsync(services, documentName, cancellationToken).ConfigureAwait(false);
        var version = services.GetRequiredService<IOptions<HttpOptions>>().Value.BuildVersion;
        return Contract.Serialize(Contract.Publish(contract, version));
    }
}
