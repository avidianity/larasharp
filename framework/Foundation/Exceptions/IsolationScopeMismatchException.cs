using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation.Exceptions;

/// <summary>Thrown when an object of one isolation scope, for example of one tenant, is used in another.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The message always names the object.")]
public sealed class IsolationScopeMismatchException(string subject) : InvalidOperationException(
    $"This {subject} belongs to another isolation scope, for example to another tenant. Resolve it again from the services of the current scope.");
