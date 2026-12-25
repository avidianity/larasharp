using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Exceptions;

/// <summary>Thrown when work for a tenant cannot run now, because the tenant is not active, does not exist, or is served by another installation.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The message always names the tenant and its state.")]
public sealed class TenantUnavailableException(string message) : InvalidOperationException(message);
