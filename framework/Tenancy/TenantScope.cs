using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy;

/// <summary>
/// Remembers the tenant that was current when its service scope started.
/// The visit of the tenant lasts at least as long as the scope, which a job that ran out of time still uses.
/// </summary>
internal sealed class TenantScope(ITenancy tenancy) : IDisposable
{
    private readonly IDisposable? visit = TenantVisits.Current?.Hold();

    internal Tenant? Tenant { get; } = tenancy.Current;

    public void Dispose() => visit?.Dispose();
}
