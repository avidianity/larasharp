using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>Reads the hostname of a tenant from the central database, so a test can send a request to it.</summary>
internal sealed class TenantHosts(TenantStore store) : ITenantHosts
{
    public async Task<string> FindAsync(string code, CancellationToken cancellationToken)
    {
        var tenant = await store.FindByCodeAsync(code, cancellationToken).ConfigureAwait(false)
            ?? throw new TenancyException($"There is no tenant '{code}'. Run 'tenant:create {code} --hostname=<hostname>' on the database of the test.");
        return tenant.Hostname ?? throw new TenancyException($"Tenant '{code}' has no hostname. Run 'tenant:hostname {code} --add=<hostname>'.");
    }
}
