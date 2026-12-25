namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The row of a cell in the central database.</summary>
/// <param name="Id">The id of the cell.</param>
/// <param name="Status">The status of the cell.</param>
/// <param name="DatabaseServer">The host and port of the server that holds its tenant databases, or null for the server of the central database.</param>
internal sealed record CellRecord(Guid Id, string Status, string? DatabaseServer)
{
    internal bool IsRetired => Status == "retired";
}
