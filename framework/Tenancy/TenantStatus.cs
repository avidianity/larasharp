namespace Larasharp.Framework.Tenancy;

/// <summary>Lifecycle state of a tenant.</summary>
public enum TenantStatus
{
    Provisioning,
    Active,
    Paused,
    Closed,
}
