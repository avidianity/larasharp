using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>Finds the hostname and the scope of a tenant in the central database, so a test can reach it.</summary>
internal sealed class TenantGateway(TenantStore store, ITenancy tenancy) : ITenantGateway
{
    public async Task<string> FindHostAsync(string code, CancellationToken cancellationToken)
    {
        var tenant = await FindAsync(code, cancellationToken).ConfigureAwait(false);
        return tenant.Hostname ?? throw new TenancyException($"Tenant '{code}' has no hostname. Run 'tenant:hostname {code} --add=<hostname>'.");
    }

    public async Task<T> RunAsync<T>(string code, Func<IServiceProvider, Task<T>> action, CancellationToken cancellationToken) =>
        await tenancy.RunAsync(await FindAsync(code, cancellationToken).ConfigureAwait(false), action).ConfigureAwait(false);

    private async Task<Tenant> FindAsync(string code, CancellationToken cancellationToken) =>
        await store.FindByCodeAsync(code, cancellationToken).ConfigureAwait(false)
            ?? throw new TenancyException($"There is no tenant '{code}'. Run 'tenant:create {code} --hostname=<hostname>' on the database of the test.");
}
