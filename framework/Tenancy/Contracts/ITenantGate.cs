namespace Larasharp.Framework.Tenancy.Contracts;

/// <summary>Decides for which tenants this installation may work, and counts the work that runs for each of them.</summary>
internal interface ITenantGate
{
    /// <summary>Gets a value indicating whether the gate refuses nothing, so nobody needs to look up a tenant only for the gate.</summary>
    bool IsAlwaysOpen => false;

    /// <summary>Gets the access at this moment. It can change at once, so work itself must use <see cref="TryEnter"/>.</summary>
    TenantAccess Check(Tenant tenant);

    /// <summary>Counts one piece of work until the result is disposed. The result is null when the work must not start.</summary>
    IDisposable? TryEnter(Tenant tenant);
}
