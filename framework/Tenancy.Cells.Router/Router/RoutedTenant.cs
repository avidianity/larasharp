namespace Larasharp.Framework.Tenancy.Router;

/// <summary>What the router knows about a tenant.</summary>
/// <param name="Id">The id of the tenant.</param>
/// <param name="Address">The address of its cell, or null when no cell with an address serves it.</param>
/// <param name="IsClosed">Whether the tenant is closed, so its pages count as unknown on a shared host.</param>
internal sealed record RoutedTenant(Guid Id, string? Address, bool IsClosed);
