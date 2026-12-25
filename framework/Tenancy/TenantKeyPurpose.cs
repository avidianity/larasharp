namespace Larasharp.Framework.Tenancy;

/// <summary>What a public key of a tenant is for. A key works for nothing else.</summary>
internal enum TenantKeyPurpose
{
    Webhook,
    WebSocket,
}
