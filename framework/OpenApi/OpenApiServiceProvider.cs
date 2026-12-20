using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OpenApi;

public sealed class OpenApiServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) => services.AddContract();
}
