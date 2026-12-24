using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>One release of the test application, which has a name in the journal.</summary>
internal sealed class Release(string root, string name) : IServiceProviderModule
{
    private readonly ReleaseJournal journal = new(root);

    public void Register(IServiceCollection services)
    {
        services.AddSingleton(this);
        TestRoutes.Controllers(typeof(ReleaseController))(services);
        services.AddTransient(static provider => new ReleaseController(
            provider.GetRequiredService<HealthCheckService>(), provider.GetRequiredService<IOptions<HttpOptions>>(), provider));
        (services.LastOrDefault(static service => service.ServiceType == typeof(JobRegistry))?.ImplementationInstance as JobRegistry)?.Add(typeof(HoldJob));
    }

    internal void Record(string entry) => journal.Add($"{name}: {entry}");
}
