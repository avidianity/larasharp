using Larasharp.Framework.Foundation.Isolation;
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
        services.TryAddSingleton(provider =>
        {
            var configuration = new ExceptionConfiguration();
            foreach (var configure in provider.GetServices<Action<ExceptionConfiguration>>())
                configure(configuration);
            return configuration;
        });
        services.TryAddSingleton<IApplicationExceptionHandler, ExceptionHandler>();
        services.TryAddSingleton<IIsolationScope>(NullIsolationScope.Instance);
        services.AddHttpContextAccessor();
    }
}
