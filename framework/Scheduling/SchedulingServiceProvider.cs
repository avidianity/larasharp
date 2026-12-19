using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Scheduling;

/// <summary>Shares the schedule across request and worker scopes.</summary>
public sealed class SchedulingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.TryAddSingleton<Schedule>();
        services.AddScoped<Scheduler>();
    }
}
