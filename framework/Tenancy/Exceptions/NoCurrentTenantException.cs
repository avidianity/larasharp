using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Exceptions;

/// <summary>Thrown when code needs a tenant and none is current.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The cause and the solution are always the same.")]
public sealed class NoCurrentTenantException() : InvalidOperationException(
    "There is no current tenant. Run the code with ITenancy.RunAsync, or use ICentralDatabase for the central database.");
