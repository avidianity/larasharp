namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The tenants of one cell at one revision of the routing.</summary>
internal sealed record CellMap(Guid Revision, IReadOnlyDictionary<Guid, TenantAssignment> Tenants);
