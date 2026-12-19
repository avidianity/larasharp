using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling;
using Larasharp.App.Routes;

namespace Larasharp.App.Providers;

internal sealed class AppServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (services.GetService<Schedule>() is { } schedule)
            ConsoleRoutes.Register(schedule);
        return Task.CompletedTask;
    }
}
