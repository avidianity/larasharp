using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Lets the test process put the jobs of a release on the queue.</summary>
internal sealed class JobTypes : IServiceProviderModule
{
    public void Register(IServiceCollection services) =>
        (services.LastOrDefault(static service => service.ServiceType == typeof(JobRegistry))?.ImplementationInstance as JobRegistry)?.Add(typeof(HoldJob));
}
