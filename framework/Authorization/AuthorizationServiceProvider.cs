using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Authorization;

public sealed class AuthorizationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) => services.AddAuthorization();
}
