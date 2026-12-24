using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Exceptions;

/// <summary>A tenant operation was refused. The message is safe to show to an operator.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "A refusal always explains itself.")]
public sealed class TenancyException(string message, Exception? innerException = null) : InvalidOperationException(message, innerException);
