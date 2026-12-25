namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>What a heartbeat reports.</summary>
/// <param name="SeenRevision">The revision of the tenants that the gate uses, or null before the first one.</param>
/// <param name="Busy">The tenants that have running work.</param>
/// <param name="IsStopping">Whether the process takes no new work.</param>
internal sealed record CellState(long? SeenRevision, IReadOnlyCollection<Guid> Busy, bool IsStopping);
