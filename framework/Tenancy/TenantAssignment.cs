namespace Larasharp.Framework.Tenancy;

/// <summary>What the central database says about a tenant that belongs to this installation or that is held.</summary>
/// <param name="DatabaseName">The database that the tenant has now.</param>
/// <param name="IsHeld">Whether the work for the tenant must wait.</param>
internal sealed record TenantAssignment(string DatabaseName, bool IsHeld);
