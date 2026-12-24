using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Counts lookups and answers each one through a delegate that a test can replace.</summary>
internal sealed class CountingTenantStore(Func<string, Task<Tenant?>> find) : ITenantStore
{
    private int calls;

    internal int Calls => calls;

    internal Func<string, Task<Tenant?>> Find { get; set; } = find;

    public Task<Tenant?> FindAsync(Guid id, CancellationToken cancellationToken = default) => CountAsync(id.ToString("D"));

    public Task<Tenant?> FindByCodeAsync(string code, CancellationToken cancellationToken = default) => CountAsync(code);

    public Task<Tenant?> FindByHostnameAsync(string hostname, CancellationToken cancellationToken = default) => CountAsync(hostname);

    public Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<string>> HostnamesAsync(Tenant tenant, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    private Task<Tenant?> CountAsync(string key)
    {
        Interlocked.Increment(ref calls);
        return Find(key);
    }
}
