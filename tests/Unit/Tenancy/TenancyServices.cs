using Larasharp.Framework.Context;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Builds the tenancy services without an application, a database, or a server.</summary>
internal static class TenancyServices
{
    internal static ServiceProvider Build(
        Func<IServiceProvider, Func<Task>, Task>? bind = null, Action<IServiceCollection>? configure = null, ITenantStore? store = null)
    {
        var services = new ServiceCollection();
        new FoundationServiceProvider().Register(services);
        new ContextServiceProvider().Register(services);
        services.AddSingleton(bind ?? (static (_, action) => action()));
        configure?.Invoke(services);
        new TenancyServiceProvider().Register(services);
        if (store is not null)
            services.AddSingleton(store);
        return services.BuildServiceProvider(validateScopes: true);
    }

    internal static Tenant NewTenant(string code) =>
        new(Guid.CreateVersion7(), code, code, "UTC", TenantStatus.Active, "tenant_" + code);
}
