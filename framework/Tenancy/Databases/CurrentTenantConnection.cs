using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Gives the database manager the connection that the active service scope has to the database of the current tenant.</summary>
internal sealed class CurrentTenantConnection(TenancyManager tenancy) : ICurrentConnection
{
    public IDatabaseConnection? Find()
    {
        if (tenancy.Current is not { } tenant)
            return null;
        var services = ActiveScope.Current.Value?.Provider
            ?? throw new NoTenantConnectionException(tenant.Code, "there is no active service scope");
        return services.GetRequiredService<TenantScope>().Tenant?.Id == tenant.Id
            ? services.GetRequiredService<IDatabaseConnection>()
            : throw new NoTenantConnectionException(tenant.Code, "the active service scope does not belong to it");
    }
}
