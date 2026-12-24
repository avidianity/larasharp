using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Exceptions;

/// <summary>Thrown when a connection of one tenant is used while another tenant, or no tenant, is current.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "A mismatch always has two sides.")]
public sealed class TenantScopeMismatchException(string tenant, string? current) : InvalidOperationException(
    $"This database connection belongs to tenant '{tenant}', but {(current is null ? "there is no current tenant" : $"the current tenant is '{current}'")}. "
    + "Resolve services from the scope that ITenancy.RunAsync passes to its action.");
