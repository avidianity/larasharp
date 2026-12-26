using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Process;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Registers the part that copies tenant databases.</summary>
internal sealed class DatabasesPart : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        new ProcessServiceProvider().Register(services);
        services.AddSingleton<DatabaseTools>();
        services.AddSingleton<ITenantDatabaseCopy, TenantDatabaseCopy>();
    }
}
