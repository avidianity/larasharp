using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Authorization;

public sealed class AuthorizationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddAuthorizationCore();
        services.TryAddScoped<IGate>(provider => new Gate(
            () => provider.GetService<IAccessActorResolver>()?.Resolve() ?? provider.GetService<AccessActor>(),
            provider));
    }
}
