using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Exceptions;

/// <summary>Thrown when the database manager has no connection of the current tenant to give. It never gives the central one instead.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The message always names the tenant.")]
public sealed class NoTenantConnectionException(string tenant, string reason) : InvalidOperationException(
    $"The database manager has no connection for the current tenant '{tenant}', because {reason}. "
    + "Use the services that ITenancy.RunAsync passes to its action, or CentralConnection() for the central database.");
