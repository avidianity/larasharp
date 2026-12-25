namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The part of a move that the target cell needs.</summary>
internal sealed record MoveRecord(Guid TenantId, string TargetDatabase, string State, string TargetCell);
