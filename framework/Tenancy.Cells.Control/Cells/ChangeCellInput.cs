namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The cell that <c>cell:drain</c> or <c>cell:retire</c> changes.</summary>
/// <param name="Id">The id, because another cell can get the name of one that was removed.</param>
/// <param name="Name">The name, for people.</param>
/// <param name="Status">The status that the operator saw. A cancellation gives it back.</param>
/// <param name="ServerGone">Whether the operator confirmed that the server of the tenant databases is gone for good.</param>
internal sealed record ChangeCellInput(Guid Id, string Name, string Status, bool ServerGone = false);
