namespace Larasharp.Framework.Testing.Leaks;

/// <summary>What the work of one tenant did.</summary>
internal sealed record LeakRun(TenantProbe Tenant, string Scope, IReadOnlyList<LeakAccess> Accesses);
