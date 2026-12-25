namespace Larasharp.Framework.Tenancy;

/// <summary>Says whether this installation may work for a tenant.</summary>
internal enum TenantAccess
{
    /// <summary>This installation works for the tenant.</summary>
    Open,

    /// <summary>No installation works for the tenant at the moment, and one of them will again soon.</summary>
    Held,

    /// <summary>Another installation works for the tenant.</summary>
    Elsewhere,
}
