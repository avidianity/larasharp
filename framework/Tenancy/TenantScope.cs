using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy;

/// <summary>Remembers the tenant that was current when its service scope started.</summary>
internal sealed class TenantScope(ITenancy tenancy)
{
    internal Tenant? Tenant { get; } = tenancy.Current;
}
