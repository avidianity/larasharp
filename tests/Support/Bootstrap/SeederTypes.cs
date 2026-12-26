using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Bootstrap;

/// <summary>Lets an application find the seeders and the job of this assembly.</summary>
internal sealed class SeederTypes : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(new ApplicationAssembly(typeof(ServiceSeeder).Assembly));
        (services.Last(static service => service.ServiceType == typeof(JobRegistry)).ImplementationInstance as JobRegistry)!.Add(typeof(ProcessJourneyOrderJob));
    }
}
