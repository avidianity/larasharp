using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OpenApi;

public sealed class OpenApiServiceProvider(OpenApiSettings settings) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Version);
        services.AddSingleton(settings);
        services.AddContract(settings);
    }
}
