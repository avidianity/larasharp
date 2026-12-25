using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Admits all work of an installation without a name, unless the process could not find out whether there are cells.</summary>
internal sealed class UnnamedGate : ITenantGate, IDisposable
{
    private TenancyException? problem;

    public bool IsAlwaysOpen => Volatile.Read(ref problem) is null;

    /// <summary>Makes every work for a tenant fail with this explanation.</summary>
    internal void Fail(TenancyException reason) => Volatile.Write(ref problem, reason);

    public TenantAccess Check(Tenant tenant)
    {
        ThrowIfUnknown();
        return TenantAccess.Open;
    }

    public IDisposable TryEnter(Tenant tenant)
    {
        ThrowIfUnknown();
        return this;
    }

    public void Dispose()
    {
        // Nothing is counted.
    }

    private void ThrowIfUnknown()
    {
        if (Volatile.Read(ref problem) is { } reason)
            throw new TenancyException(reason.Message, reason);
    }
}
