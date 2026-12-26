namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>The input of the action <c>tenant.drop-copy</c>.</summary>
/// <param name="Tenant">The code of the tenant.</param>
/// <param name="Moves">The finished moves whose old databases the operator meant.</param>
internal sealed record DropCopyInput(string Tenant, IReadOnlyList<Guid> Moves);
