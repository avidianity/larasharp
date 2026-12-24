using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Tenancy;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Gives the tenant seeder work to do, and one memory cache to all commands of a test.</summary>
internal sealed class SeederModule(Func<Task> action) : IServiceProviderModule, IDisposable
{
    private readonly ArrayCache cache = new();

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(new SeederAction(action));
        services.AddKeyedSingleton<ICacheDriver>("array", cache);
    }

    public void Dispose() => cache.Dispose();
}
