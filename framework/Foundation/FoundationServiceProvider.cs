using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Foundation;

public sealed class FoundationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddSingleton<Clock>();
        services.AddSingleton<TimeProvider>(provider => provider.GetRequiredService<Clock>());
        services.AddHttpContextAccessor();
    }
}
