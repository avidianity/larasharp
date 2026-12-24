namespace Larasharp.Framework.Tenancy.Contracts;

/// <summary>Reads tenants from the central database.</summary>
public interface ITenantStore
{
    Task<Tenant?> FindAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Tenant?> FindByCodeAsync(string code, CancellationToken cancellationToken = default);
    Task<Tenant?> FindByHostnameAsync(string hostname, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> HostnamesAsync(Tenant tenant, CancellationToken cancellationToken = default);
}
