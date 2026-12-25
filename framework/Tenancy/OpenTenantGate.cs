using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy;

/// <summary>Admits all work, because one installation serves every tenant.</summary>
internal sealed class OpenTenantGate : ITenantGate, IDisposable
{
    public bool IsAlwaysOpen => true;

    public TenantAccess Check(Tenant tenant) => TenantAccess.Open;

    public IDisposable TryEnter(Tenant tenant) => this;

    public void Dispose()
    {
        // Nothing is counted.
    }
}
