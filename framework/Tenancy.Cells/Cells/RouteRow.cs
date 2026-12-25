namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>One row of the query that reads all routes at once.</summary>
/// <param name="Kind">What the row describes: the revision, a cell, a tenant, a hostname, or a key.</param>
/// <param name="Id">The revision, the cell, or the tenant that the row belongs to.</param>
/// <param name="CellId">The cell of a tenant, or null.</param>
/// <param name="Name">The address of the cell, the code of the tenant, the hostname, or the key. A revision has none.</param>
/// <param name="Flag">Whether a cell is active, or whether a tenant is closed.</param>
/// <param name="Place">The place of a cell in the order of the versions, with the newest first.</param>
internal sealed record RouteRow(string Kind, Guid? Id, Guid? CellId, string Name, bool Flag, long Place = 0);
