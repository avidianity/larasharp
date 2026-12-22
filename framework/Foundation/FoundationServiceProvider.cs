using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Foundation;

public sealed class FoundationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<Clock>();
        services.TryAddSingleton<TimeProvider>(provider => provider.GetRequiredService<Clock>());
        services.AddHttpContextAccessor();
    }
}
