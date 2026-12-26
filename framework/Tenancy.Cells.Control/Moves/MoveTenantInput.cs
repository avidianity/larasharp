namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>What an operator asked for with <c>tenant:move</c>.</summary>
/// <param name="Tenant">The code of the tenant.</param>
/// <param name="Cell">The name of the cell that gets the tenant.</param>
/// <param name="IsBack">Whether the tenant goes back to its old database, without the changes since then.</param>
/// <param name="Last">
/// The last finished move of the tenant when the command started, which a way back undoes.
/// It also makes the input of each new move different, so the same command never joins an operation whose move already ended.
/// </param>
/// <param name="DrainSeconds">How long the work of the old cell may still take.</param>
/// <param name="PrepareMinutes">How long the preparation in the new cell may take.</param>
/// <param name="SourceKeys">The fingerprints of the keys with which the old cell can have encrypted rows, for a later way back. A way back has none.</param>
internal sealed record MoveTenantInput(string Tenant, string Cell, bool IsBack, Guid? Last, int DrainSeconds, int PrepareMinutes, IReadOnlyList<string>? SourceKeys = null);
