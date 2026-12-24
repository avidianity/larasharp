using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Exceptions;

/// <summary>Thrown when a job cannot run because its tenant is not active or does not exist.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The message always names the tenant and its state.")]
public sealed class TenantUnavailableException(string message) : InvalidOperationException(message);
